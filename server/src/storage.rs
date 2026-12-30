use crate::{
    auth::{Auth, audit, hash},
    error::{ApiError, ApiResult},
    state::App,
};
use axum::{
    Json,
    body::Body,
    extract::{Multipart, Path, Query, State},
    http::{HeaderValue, StatusCode},
    response::{IntoResponse, Response},
};
use base64::{Engine, engine::general_purpose::URL_SAFE_NO_PAD};
use image::{GenericImageView, ImageFormat, ImageReader};
use serde::Deserialize;
use serde_json::{Value, json};
use sqlx::Row;
use std::io::Cursor;
use tokio::io::AsyncWriteExt;
use uuid::Uuid;

pub const MAX_IMAGE: usize = 25 * 1024 * 1024;
pub const MAX_PIXELS: u64 = 40_000_000;
const REFERENCE_QUOTA: i64 = 100 * 1024 * 1024;
const REFERENCE_LINK_PURPOSE: &[u8] = b"reference-link";

pub async fn reference_settings(app: &App) -> ApiResult<Value> {
    Ok(
        sqlx::query_scalar("SELECT value FROM app_settings WHERE key='image_input_settings'")
            .fetch_one(&app.pool)
            .await?,
    )
}

pub fn require_reference_enabled(settings: &Value) -> ApiResult<()> {
    if settings["enabled"] == true {
        Ok(())
    } else {
        Err(ApiError::conflict(
            "IMAGE_INPUT_DISABLED",
            "管理员已关闭图生图",
        ))
    }
}

fn reference_storage_error() -> ApiError {
    ApiError::new(
        StatusCode::INTERNAL_SERVER_ERROR,
        "REFERENCE_UNAVAILABLE",
        "参考图无法读取或解密",
    )
}

pub async fn cleanup_unreferenced(app: &App) -> ApiResult<()> {
    let mut transaction = app.pool.begin().await?;
    let candidates = sqlx::query_scalar::<_, Uuid>(
        "SELECT id FROM assets WHERE kind='reference' AND created_at < now()-interval '24 hours'
         AND NOT EXISTS (SELECT 1 FROM task_reference_assets WHERE asset_id=assets.id)
         FOR UPDATE SKIP LOCKED",
    )
    .fetch_all(&mut *transaction)
    .await?;
    sqlx::query("DELETE FROM assets WHERE id=ANY($1) AND NOT EXISTS (SELECT 1 FROM task_reference_assets WHERE asset_id=assets.id)")
        .bind(&candidates).execute(&mut *transaction).await?;
    transaction.commit().await?;
    for directory in ["images", "thumbnails", "receipts", "plugins", "previews"] {
        let mut entries = match tokio::fs::read_dir(app.config.data_dir.join(directory)).await {
            Err(error)
                if directory == "previews" && error.kind() == std::io::ErrorKind::NotFound =>
            {
                continue;
            }
            other => other?,
        };
        while let Some(entry) = entries.next_entry().await? {
            if !entry.file_type().await?.is_file() {
                continue;
            }
            let metadata = entry.metadata().await?;
            let age = metadata.modified()?.elapsed().unwrap_or_default();
            let filename = entry.file_name().to_string_lossy().into_owned();
            // A preview is written only after its original. Remove a missing
            // original's sidecar even if that sidecar is younger than 24h.
            if directory == "previews"
                && let Some(stem) = filename.strip_suffix(".webp")
                && let Ok(id) = Uuid::parse_str(stem)
            {
                if !tokio::fs::try_exists(app.config.data_dir.join(format!("images/{id}.bin")))
                    .await?
                {
                    remove_preview(&app.config.data_dir, id).await?;
                }
                continue;
            }
            if age < std::time::Duration::from_secs(86400) {
                continue;
            }
            let key = format!("{directory}/{filename}");
            let temporary = filename.ends_with(".tmp");
            let orphan = if matches!(directory, "images" | "thumbnails") && !temporary {
                !sqlx::query_scalar::<_, bool>(
                    "SELECT EXISTS(SELECT 1 FROM assets WHERE object_key=$1 OR thumbnail_key=$1)",
                )
                .bind(&key)
                .fetch_one(&app.pool)
                .await?
            } else {
                false
            };
            if temporary || orphan {
                tokio::fs::remove_file(entry.path()).await?;
                if directory == "images"
                    && let Some(stem) = filename.strip_suffix(".bin")
                    && let Ok(id) = Uuid::parse_str(stem)
                {
                    remove_preview(&app.config.data_dir, id).await?;
                }
            }
        }
    }
    Ok(())
}
fn preview_key(id: Uuid) -> String {
    format!("previews/{id}.webp")
}
async fn remove_preview(root: &std::path::Path, id: Uuid) -> std::io::Result<()> {
    match tokio::fs::remove_file(root.join(preview_key(id))).await {
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(()),
        result => result,
    }
}
pub async fn atomic_write(app: &App, key: &str, bytes: &[u8]) -> ApiResult<()> {
    let path = app.config.data_dir.join(key);
    if let Some(parent) = path.parent() {
        tokio::fs::create_dir_all(parent).await?;
    }
    let temporary = path.with_extension(format!("{}.tmp", Uuid::new_v4()));
    let mut file = tokio::fs::OpenOptions::new()
        .create_new(true)
        .write(true)
        .open(&temporary)
        .await?;
    file.write_all(bytes).await?;
    file.sync_all().await?;
    drop(file);
    tokio::fs::rename(temporary, path).await?;
    Ok(())
}
pub async fn save(
    app: &App,
    user_id: Uuid,
    task_id: Option<Uuid>,
    kind: &str,
    bytes: Vec<u8>,
) -> ApiResult<Value> {
    save_image(app, user_id, task_id, kind, bytes, None).await
}

async fn save_image(
    app: &App,
    user_id: Uuid,
    task_id: Option<Uuid>,
    kind: &str,
    bytes: Vec<u8>,
    declared_mime: Option<String>,
) -> ApiResult<Value> {
    if bytes.is_empty() || bytes.len() > MAX_IMAGE {
        return Err(ApiError::validation("图片必须介于 1 字节和 25 MiB 之间"));
    }
    let permit = app
        .image_slots
        .clone()
        .acquire_owned()
        .await
        .map_err(|_| ApiError::validation("图片处理已关闭"))?;
    let preview_config =
        (kind == "result" && app.config.preview.enabled).then(|| app.config.preview.clone());
    let (bytes, thumbnail, mime, width, height, result_preview) =
        tokio::task::spawn_blocking(move || -> ApiResult<_> {
            let _permit = permit;
            let format = image::guess_format(&bytes)
                .map_err(|_| ApiError::validation("文件头不是有效图片"))?;
            let mime = match format {
                ImageFormat::Png => "image/png",
                ImageFormat::Jpeg => "image/jpeg",
                ImageFormat::WebP => "image/webp",
                _ => return Err(ApiError::validation("仅支持 PNG/JPEG/WebP")),
            };
            if declared_mime.is_some_and(|declared| declared != mime) {
                return Err(ApiError::validation("上传声明的图片类型与真实内容不符"));
            }
            let (width, height) = ImageReader::with_format(Cursor::new(&bytes), format)
                .into_dimensions()
                .map_err(|_| ApiError::validation("无法读取图片尺寸"))?;
            if u64::from(width) * u64::from(height) > MAX_PIXELS || width == 0 || height == 0 {
                return Err(ApiError::validation("图片像素超过 40 MP 或尺寸无效"));
            }
            let mut reader = ImageReader::with_format(Cursor::new(&bytes), format);
            let mut limits = image::Limits::default();
            limits.max_alloc = Some(256 * 1024 * 1024);
            reader.limits(limits);
            let decoded = reader
                .decode()
                .map_err(|_| ApiError::validation("图片无法解码或解码资源超限"))?;
            let mut thumbnail = Cursor::new(Vec::new());
            decoded
                .thumbnail(360, 360)
                .write_to(&mut thumbnail, ImageFormat::Png)
                .map_err(|_| ApiError::validation("缩略图编码失败"))?;
            let (width, height) = decoded.dimensions();
            // Reuse the validated decode and the existing bounded image worker.
            let result_preview = preview_config.and_then(|config| {
                match std::panic::catch_unwind(|| config.encode(&decoded)) {
                    Ok(Ok(bytes)) => Some(bytes),
                    Ok(Err(error)) => {
                        tracing::warn!(%error, "result preview encoding failed");
                        None
                    }
                    Err(_) => {
                        tracing::warn!("result preview encoder panicked");
                        None
                    }
                }
            });
            Ok((
                bytes,
                thumbnail.into_inner(),
                mime,
                width,
                height,
                result_preview,
            ))
        })
        .await
        .map_err(|_| ApiError::validation("图片处理失败"))??;
    let id = Uuid::new_v4();
    let mut transaction = app.pool.begin().await?;
    let reference = kind == "reference";
    if reference {
        sqlx::query("SELECT pg_advisory_xact_lock(hashtextextended($1,734205))")
            .bind(user_id.to_string())
            .execute(&mut *transaction)
            .await?;
        let settings: Value = sqlx::query_scalar(
            "SELECT value FROM app_settings WHERE key='image_input_settings' FOR SHARE",
        )
        .fetch_one(&mut *transaction)
        .await?;
        require_reference_enabled(&settings)?;
        if bytes.len() as u64 > settings["max_bytes"].as_u64().unwrap_or(0) {
            return Err(ApiError::validation("图片超过管理员设置的单张上传上限"));
        }
        let used: i64 = sqlx::query_scalar("SELECT COALESCE(sum(byte_size),0)::bigint FROM assets WHERE user_id=$1 AND kind='reference'")
            .bind(user_id).fetch_one(&mut *transaction).await?;
        if used + bytes.len() as i64 > REFERENCE_QUOTA {
            return Err(ApiError::conflict(
                "REFERENCE_QUOTA",
                "已达到 100 MiB 参考图上传配额",
            ));
        }
    }
    let key = if reference {
        format!("images/reference-{id}.bin")
    } else {
        format!("images/{id}.bin")
    };
    let thumbnail_key = if reference {
        format!("thumbnails/reference-{id}.bin")
    } else {
        format!("thumbnails/{id}.png")
    };
    let byte_size = bytes.len();
    let digest = hash(&bytes);
    let (object, preview) = if reference {
        let config = app.config.clone();
        let object_purpose = key.clone();
        let thumbnail_purpose = thumbnail_key.clone();
        tokio::task::spawn_blocking(move || {
            Ok::<_, anyhow::Error>((
                config.seal(object_purpose.as_bytes(), &bytes)?,
                config.seal(thumbnail_purpose.as_bytes(), &thumbnail)?,
            ))
        })
        .await
        .map_err(|_| reference_storage_error())?
        .map_err(|_| reference_storage_error())?
    } else {
        (bytes, thumbnail)
    };
    atomic_write(app, &key, &object).await?;
    atomic_write(app, &thumbnail_key, &preview).await?;
    if let Some(data) = result_preview
        && let Err(error) = atomic_write(app, &preview_key(id), &data).await
    {
        tracing::warn!(%id, ?error, "cannot persist result preview; using gallery thumbnail");
    }
    sqlx::query("INSERT INTO assets(id,user_id,task_id,kind,object_key,thumbnail_key,digest,mime,width,height,byte_size) VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11)")
        .bind(id).bind(user_id).bind(task_id).bind(kind).bind(key).bind(thumbnail_key).bind(digest)
        .bind(mime).bind(width as i32).bind(height as i32).bind(byte_size as i64).execute(&mut *transaction).await?;
    transaction.commit().await?;
    Ok(asset_info(id, mime, width, height, byte_size))
}

fn asset_info(id: Uuid, mime: &str, width: u32, height: u32, size: usize) -> Value {
    json!({"id":id,"mime":mime,"width":width,"height":height,"byte_size":size,"preview_url":format!("/api/v1/assets/{id}/preview"),"download_url":format!("/api/v1/assets/{id}/download")})
}

struct StagedReference(std::path::PathBuf);
impl Drop for StagedReference {
    fn drop(&mut self) {
        let _ = std::fs::remove_file(&self.0);
    }
}

pub async fn upload_reference(
    State(app): State<App>,
    auth: Auth,
    multipart: Multipart,
) -> ApiResult<(StatusCode, Json<Value>)> {
    auth.user.require("image.generate")?;
    auth.user.require("task.read_own")?;
    let settings = reference_settings(&app).await?;
    require_reference_enabled(&settings)?;
    let limit = settings["max_bytes"]
        .as_u64()
        .unwrap_or(0)
        .min(MAX_IMAGE as u64) as usize;
    let (bytes, mime) = tokio::time::timeout(
        std::time::Duration::from_secs(60),
        stage_reference(&app, multipart, limit),
    )
    .await
    .map_err(|_| {
        ApiError::new(
            StatusCode::REQUEST_TIMEOUT,
            "REFERENCE_UPLOAD_TIMEOUT",
            "参考图上传超时",
        )
    })??;
    let mut asset = save_image(&app, auth.user.id, None, "reference", bytes, Some(mime)).await?;
    asset["reference_id"] = asset["id"].clone();
    Ok((StatusCode::CREATED, Json(asset)))
}

async fn stage_reference(
    app: &App,
    mut multipart: Multipart,
    limit: usize,
) -> ApiResult<(Vec<u8>, String)> {
    let mut field = multipart
        .next_field()
        .await
        .map_err(|_| ApiError::validation("上传内容无效或超限"))?
        .filter(|field| field.name() == Some("image"))
        .ok_or_else(|| ApiError::validation("请上传一个 image 文件"))?;
    let mime = field
        .content_type()
        .filter(|mime| matches!(*mime, "image/png" | "image/jpeg" | "image/webp"))
        .ok_or_else(|| ApiError::validation("仅支持 PNG/JPEG/WebP"))?
        .to_string();
    let staged = StagedReference(
        app.config
            .data_dir
            .join(format!("images/reference-{}.tmp", Uuid::new_v4())),
    );
    let mut options = tokio::fs::OpenOptions::new();
    options.write(true).create_new(true);
    #[cfg(unix)]
    options.mode(0o600);
    let mut file = options.open(&staged.0).await?;
    let mut size = 0;
    while let Some(chunk) = field
        .chunk()
        .await
        .map_err(|_| ApiError::validation("上传读取失败"))?
    {
        size += chunk.len();
        if size > limit {
            return Err(ApiError::validation(format!(
                "图片超过管理员设置的 {:.2} MiB 上限",
                limit as f64 / 1048576.0
            )));
        }
        file.write_all(&chunk).await?;
    }
    file.flush().await?;
    drop(file);
    drop(field);
    if multipart
        .next_field()
        .await
        .map_err(|_| ApiError::validation("上传格式无效"))?
        .is_some()
    {
        return Err(ApiError::validation("每次只能上传一个 image 文件"));
    }
    let bytes = tokio::fs::read(&staged.0).await?;
    Ok((bytes, mime))
}

pub async fn object_bytes(app: &App, key: &str, reference: bool) -> ApiResult<Vec<u8>> {
    let bytes = tokio::fs::read(app.config.data_dir.join(key)).await?;
    if !reference {
        return Ok(bytes);
    }
    let config = app.config.clone();
    let purpose = key.as_bytes().to_vec();
    tokio::task::spawn_blocking(move || config.open(&purpose, &bytes))
        .await
        .map_err(|_| reference_storage_error())?
        .map_err(|_| reference_storage_error())
}

pub fn signed_reference(app: &App, task: Uuid, asset: Uuid) -> ApiResult<String> {
    let expires = chrono::Utc::now().timestamp() + 600;
    let claims = format!("{task}:{asset}:{expires}");
    let token = app
        .config
        .seal(REFERENCE_LINK_PURPOSE, claims.as_bytes())
        .map_err(|_| reference_storage_error())?;
    Ok(format!(
        "{}/api/v1/images/reference/{}",
        app.config.origin,
        URL_SAFE_NO_PAD.encode(token)
    ))
}

pub async fn reference_link(
    State(app): State<App>,
    Path(token): Path<String>,
) -> ApiResult<Response> {
    if token.len() > 160 {
        return Err(ApiError::missing());
    }
    let token = URL_SAFE_NO_PAD
        .decode(token)
        .map_err(|_| ApiError::missing())?;
    let claims = app
        .config
        .open(REFERENCE_LINK_PURPOSE, &token)
        .map_err(|_| ApiError::missing())?;
    let claims = std::str::from_utf8(&claims).map_err(|_| ApiError::missing())?;
    let Some((task, rest)) = claims.split_once(':') else {
        return Err(ApiError::missing());
    };
    let Some((asset, expires)) = rest.split_once(':') else {
        return Err(ApiError::missing());
    };
    let task = task.parse::<Uuid>().map_err(|_| ApiError::missing())?;
    let asset = asset.parse::<Uuid>().map_err(|_| ApiError::missing())?;
    if expires.parse::<i64>().map_err(|_| ApiError::missing())? <= chrono::Utc::now().timestamp() {
        return Err(ApiError::missing());
    }
    let row = sqlx::query("SELECT a.object_key,a.kind,a.mime FROM task_reference_assets r JOIN assets a ON a.id=r.asset_id JOIN tasks t ON t.id=r.task_id AND a.user_id=t.user_id WHERE r.task_id=$1 AND a.id=$2")
        .bind(task).bind(asset).fetch_optional(&app.pool).await?.ok_or_else(ApiError::missing)?;
    let bytes = object_bytes(
        &app,
        row.get("object_key"),
        row.get::<&str, _>("kind") == "reference",
    )
    .await?;
    let mime = HeaderValue::from_str(row.get("mime")).map_err(|_| reference_storage_error())?;
    Ok(([("content-type", mime)], Body::from(bytes)).into_response())
}
pub async fn upload(
    State(app): State<App>,
    auth: Auth,
    mut multipart: Multipart,
) -> ApiResult<(StatusCode, Json<Value>)> {
    auth.user.require("image.generate")?;
    let mut image = None;
    while let Some(mut field) = multipart
        .next_field()
        .await
        .map_err(|_| ApiError::validation("上传内容无效或超限"))?
    {
        if field.name() != Some("image") || image.is_some() {
            return Err(ApiError::validation("必须只上传一张 image"));
        }
        let mut bytes = Vec::new();
        while let Some(chunk) = field
            .chunk()
            .await
            .map_err(|_| ApiError::validation("上传读取失败"))?
        {
            if bytes.len() + chunk.len() > MAX_IMAGE {
                return Err(ApiError::validation("图片超过 25 MiB"));
            }
            bytes.extend_from_slice(&chunk);
        }
        image = Some(bytes);
    }
    let asset = save(
        &app,
        auth.user.id,
        None,
        "input",
        image.ok_or_else(|| ApiError::validation("缺少原图"))?,
    )
    .await?;
    Ok((StatusCode::CREATED, Json(asset)))
}
#[derive(Default, Deserialize)]
pub struct PreviewQuery {
    pub thumb: Option<bool>,
    pub result: Option<bool>,
}
async fn read(
    app: &App,
    auth: Auth,
    id: Uuid,
    download: bool,
    query: PreviewQuery,
) -> ApiResult<Response> {
    let row = sqlx::query("SELECT * FROM assets WHERE id=$1")
        .bind(id)
        .fetch_optional(&app.pool)
        .await?
        .ok_or_else(ApiError::missing)?;
    let owner: Uuid = row.get("user_id");
    if owner != auth.user.id && auth.user.role != "admin" {
        return Err(ApiError::missing());
    }
    auth.user.require("task.read_own")?;
    if download {
        auth.user.require("asset.download_own")?;
    }
    if owner != auth.user.id {
        audit(
            app,
            auth.user.id,
            id,
            "asset.admin_read",
            json!({"download":download}),
        )
        .await?;
    }
    let result = query.result.unwrap_or(false);
    if result && row.get::<&str, _>("kind") != "result" {
        return Err(ApiError::missing());
    }
    let thumbnail = query.thumb.unwrap_or(false);
    let compressed = if result && !thumbnail && app.config.preview.enabled {
        tokio::fs::read(app.config.data_dir.join(preview_key(id)))
            .await
            .ok()
    } else {
        None
    };
    let (bytes, mime) = if let Some(bytes) = compressed {
        (bytes, String::from("image/webp"))
    } else {
        let thumbnail = thumbnail || result;
        let key: String = row.get(if thumbnail {
            "thumbnail_key"
        } else {
            "object_key"
        });
        let bytes = object_bytes(app, &key, row.get::<&str, _>("kind") == "reference").await?;
        let mime = if thumbnail {
            "image/png".to_string()
        } else {
            row.get::<String, _>("mime")
        };
        (bytes, mime)
    };
    let length = bytes.len();
    let mut response = Body::from(bytes).into_response();
    response.headers_mut().insert(
        "content-type",
        HeaderValue::from_str(&mime).map_err(|_| ApiError::validation("格式错误"))?,
    );
    response.headers_mut().insert(
        "content-length",
        HeaderValue::from_str(&length.to_string()).unwrap(),
    );
    response.headers_mut().insert(
        "cache-control",
        HeaderValue::from_static("private, no-store"),
    );
    if download {
        let extension = match mime.as_str() {
            "image/jpeg" => "jpg",
            "image/webp" => "webp",
            _ => "png",
        };
        response.headers_mut().insert(
            "content-disposition",
            HeaderValue::from_str(&format!(
                "attachment; filename=\"newphoto-{id}.{extension}\""
            ))
            .unwrap(),
        );
    }
    Ok(response)
}
pub async fn preview(
    State(app): State<App>,
    auth: Auth,
    Path(id): Path<Uuid>,
    Query(query): Query<PreviewQuery>,
) -> ApiResult<Response> {
    read(&app, auth, id, false, query).await
}
pub async fn download(
    State(app): State<App>,
    auth: Auth,
    Path(id): Path<Uuid>,
) -> ApiResult<Response> {
    read(&app, auth, id, true, PreviewQuery::default()).await
}
