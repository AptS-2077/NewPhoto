use crate::{
    admin::ListQuery,
    auth::{Auth, audit_with},
    error::{ApiError, ApiResult, reject_unknown, text},
    state::App,
};
use axum::{
    Json,
    extract::{Path, Query, State},
    http::StatusCode,
};
use chrono::{DateTime, Utc};
use serde_json::{Value, json};
use sqlx::{PgConnection, Row};
use uuid::Uuid;

pub const MAX_UNITS: i64 = 1_000_000;
const MAX_REASON_CHARS: usize = 500;
const COUNT: &str = "count";
const MONTH: &str = "month";
// 同一语句的时间戳固定。写入时必须在拿到用户锁之后另起语句取时间。
const PERIOD_START: &str =
    "(date_trunc('month', statement_timestamp() AT TIME ZONE 'UTC') AT TIME ZONE 'UTC')";
const RESETS_AT: &str = "((date_trunc('month', statement_timestamp() AT TIME ZONE 'UTC') + interval '1 month') AT TIME ZONE 'UTC')";

pub struct Charge {
    pub period_start: DateTime<Utc>,
    pub created_at: DateTime<Utc>,
}

struct Quota {
    metering_mode: String,
    base_limit: i64,
    granted: i64,
    used: i64,
    as_of: DateTime<Utc>,
    period_start: DateTime<Utc>,
    resets_at: DateTime<Utc>,
}
impl Quota {
    fn limit(&self) -> i64 {
        self.base_limit + self.granted
    }
    fn view(&self) -> Value {
        usage_view(
            &self.metering_mode,
            self.used,
            self.base_limit,
            self.granted,
            self.resets_at,
        )
    }
    fn ensure_available(&self) -> ApiResult<()> {
        if self.metering_mode != COUNT {
            return Err(ApiError::new(
                StatusCode::NOT_IMPLEMENTED,
                "QUOTA_METERING_NOT_IMPLEMENTED",
                "当前账号的计量方式尚未开放，请联系管理员",
            )
            .with_details(self.view()));
        }
        if self.used >= self.limit() {
            return Err(ApiError::new(
                StatusCode::TOO_MANY_REQUESTS,
                "QUOTA_COUNT_EXCEEDED",
                format!(
                    "本周期生成次数已用完，将于 {} UTC 重置",
                    self.resets_at.format("%Y-%m-%d %H:%M")
                ),
            )
            .with_details(self.view()));
        }
        Ok(())
    }
}

/// 尚未实现的计量方式不返回用量数字，避免看起来已经支持。
fn usage_view(
    metering_mode: &str,
    used: i64,
    base_limit: i64,
    granted: i64,
    resets_at: DateTime<Utc>,
) -> Value {
    let counted = metering_mode == COUNT;
    json!({
        "metering_mode": metering_mode,
        "field": metering_mode,
        "used": counted.then_some(used),
        "limit": counted.then_some(base_limit + granted),
        "base_limit": counted.then_some(base_limit),
        "granted": counted.then_some(granted),
        "period": MONTH,
        "resets_at": resets_at,
    })
}

/// 长期上限跨月共享，且未配置上限时没有 user_quotas 行。先锁用户，再锁用量。
async fn lock_current(
    connection: &mut PgConnection,
    user_id: Uuid,
    default_limit: i64,
) -> ApiResult<Quota> {
    sqlx::query("SELECT id FROM users WHERE id=$1 AND deleted_at IS NULL FOR NO KEY UPDATE")
        .bind(user_id)
        .fetch_optional(&mut *connection)
        .await?
        .ok_or_else(ApiError::missing)?;
    let (as_of, period_start, resets_at): (DateTime<Utc>, DateTime<Utc>, DateTime<Utc>) =
        sqlx::query_as(&format!(
            "SELECT statement_timestamp(), {PERIOD_START}, {RESETS_AT}"
        ))
        .fetch_one(&mut *connection)
        .await?;
    sqlx::query("INSERT INTO quota_usage(user_id,metering_mode,period_kind,period_start) VALUES($1,'count','month',$2) ON CONFLICT DO NOTHING")
        .bind(user_id)
        .bind(period_start)
        .execute(&mut *connection)
        .await?;
    let used = sqlx::query_scalar("SELECT units_used FROM quota_usage WHERE user_id=$1 AND metering_mode='count' AND period_kind='month' AND period_start=$2 FOR UPDATE")
        .bind(user_id)
        .bind(period_start)
        .fetch_one(&mut *connection)
        .await?;
    // 必须是取得行锁之后的独立语句，才能看到前一个事务刚提交的额度。
    let limits = sqlx::query("SELECT COALESCE((SELECT metering_mode FROM user_quotas WHERE user_id=$1),'count') AS metering_mode,COALESCE((SELECT count_period_limit::bigint FROM user_quotas WHERE user_id=$1),$2) AS base_limit,(SELECT COALESCE(sum(amount),0)::bigint FROM quota_grants WHERE user_id=$1 AND period_start=$3) AS granted")
        .bind(user_id)
        .bind(default_limit)
        .bind(period_start)
        .fetch_one(&mut *connection)
        .await?;
    Ok(Quota {
        metering_mode: limits.get("metering_mode"),
        base_limit: limits.get("base_limit"),
        granted: limits.get("granted"),
        used,
        as_of,
        period_start,
        resets_at,
    })
}

/// 扣减一次并返回所属周期。调用方须在同一事务中插入任务并记录该周期。
pub async fn consume(
    connection: &mut PgConnection,
    user_id: Uuid,
    default_limit: i64,
) -> ApiResult<Charge> {
    let quota = lock_current(connection, user_id, default_limit).await?;
    quota.ensure_available()?;
    sqlx::query("UPDATE quota_usage SET units_used=units_used+1 WHERE user_id=$1 AND metering_mode='count' AND period_kind='month' AND period_start=$2")
        .bind(user_id)
        .bind(quota.period_start)
        .execute(connection)
        .await?;
    Ok(Charge {
        period_start: quota.period_start,
        created_at: quota.as_of,
    })
}

/// 失败任务退回原扣减周期；quota_refunded_at 保证同一任务只退一次。
pub async fn refund_failed(connection: &mut PgConnection, task_id: Uuid) -> ApiResult<()> {
    sqlx::query("WITH refunded AS (UPDATE tasks SET quota_refunded_at=now() WHERE id=$1 AND status='failed' AND quota_period_start IS NOT NULL AND quota_refunded_at IS NULL RETURNING user_id,quota_period_start) UPDATE quota_usage q SET units_used=GREATEST(q.units_used-1,0) FROM refunded r WHERE q.user_id=r.user_id AND q.metering_mode='count' AND q.period_kind='month' AND q.period_start=r.quota_period_start")
        .bind(task_id)
        .execute(connection)
        .await?;
    Ok(())
}

pub async fn usage(State(app): State<App>, auth: Auth) -> ApiResult<Json<Value>> {
    let mut transaction = app.pool.begin().await?;
    let quota = lock_current(
        &mut transaction,
        auth.user.id,
        app.config.default_count_limit,
    )
    .await?;
    transaction.commit().await?;
    Ok(Json(quota.view()))
}

pub async fn list(
    State(app): State<App>,
    auth: Auth,
    Query(query): Query<ListQuery>,
) -> ApiResult<Json<Value>> {
    auth.user.admin()?;
    let (limit, offset) = query.paging();
    let rows = sqlx::query(&format!("SELECT u.id,u.username,u.display_name,u.role,COALESCE(l.metering_mode,'count') AS metering_mode,COALESCE(l.count_period_limit::bigint,$1) AS base_limit,COALESCE(q.units_used,0) AS used,(SELECT COALESCE(sum(g.amount),0)::bigint FROM quota_grants g WHERE g.user_id=u.id AND g.period_start={PERIOD_START}) AS granted,{RESETS_AT} AS resets_at FROM users u LEFT JOIN user_quotas l ON l.user_id=u.id LEFT JOIN quota_usage q ON q.user_id=u.id AND q.metering_mode='count' AND q.period_kind='month' AND q.period_start={PERIOD_START} WHERE u.deleted_at IS NULL AND (u.username ILIKE $2 OR u.display_name ILIKE $2 OR u.id::text ILIKE $2) ORDER BY u.created_at DESC,u.id LIMIT $3 OFFSET $4"))
        .bind(app.config.default_count_limit)
        .bind(query.search())
        .bind(limit)
        .bind(offset)
        .fetch_all(&app.pool)
        .await?;
    let items: Vec<Value> = rows
        .iter()
        .map(|row| {
            json!({
                "user_id": row.get::<Uuid, _>("id"),
                "username": row.get::<String, _>("username"),
                "display_name": row.get::<String, _>("display_name"),
                "role": row.get::<String, _>("role"),
                "quota": usage_view(
                    row.get("metering_mode"),
                    row.get("used"),
                    row.get("base_limit"),
                    row.get("granted"),
                    row.get("resets_at"),
                ),
            })
        })
        .collect();
    Ok(Json(
        json!({"has_more":items.len()==limit as usize,"items":items,"page":offset/limit+1,"per_page":limit,"server_now":Utc::now()}),
    ))
}

fn units(body: &Value, key: &str, minimum: i64) -> ApiResult<i64> {
    body[key]
        .as_i64()
        .filter(|value| (minimum..=MAX_UNITS).contains(value))
        .ok_or_else(|| {
            ApiError::validation(format!("字段 {key} 须为 {minimum}–{MAX_UNITS} 的整数"))
        })
}

fn metering_unsupported() -> ApiError {
    ApiError::new(
        StatusCode::BAD_REQUEST,
        "QUOTA_METERING_UNSUPPORTED",
        "按 token 计量尚未开放，目前只支持按次数",
    )
}

pub async fn set_limit(
    State(app): State<App>,
    auth: Auth,
    Path(id): Path<Uuid>,
    Json(body): Json<Value>,
) -> ApiResult<Json<Value>> {
    auth.user.admin()?;
    reject_unknown(
        &body,
        &["metering_mode", "count_period_limit", "count_period"],
    )?;
    match body.get("metering_mode").map(Value::as_str) {
        None | Some(Some(COUNT)) => {}
        Some(Some("tokens")) => return Err(metering_unsupported()),
        _ => return Err(ApiError::validation("metering_mode 无效")),
    }
    if body
        .get("count_period")
        .is_some_and(|period| period != MONTH)
    {
        return Err(ApiError::validation("count_period 目前只支持 month"));
    }
    let new_limit = units(&body, "count_period_limit", 0)?;
    let mut transaction = app.pool.begin().await?;
    let previous = lock_current(&mut transaction, id, app.config.default_count_limit).await?;
    let updated = Quota {
        metering_mode: COUNT.into(),
        base_limit: new_limit,
        ..previous
    };
    if updated.limit() < updated.used {
        return Err(ApiError::conflict(
            "QUOTA_LIMIT_BELOW_USED",
            format!("可用上限不能低于本周期已用量 {}", updated.used),
        )
        .with_details(json!({"used":updated.used,"granted":updated.granted})));
    }
    sqlx::query("INSERT INTO user_quotas(user_id,metering_mode,count_period_limit,count_period,updated_by,updated_at) VALUES($1,'count',$2::bigint::integer,'month',$3,$4) ON CONFLICT(user_id) DO UPDATE SET metering_mode=EXCLUDED.metering_mode,count_period_limit=EXCLUDED.count_period_limit,count_period=EXCLUDED.count_period,updated_at=EXCLUDED.updated_at,updated_by=EXCLUDED.updated_by")
        .bind(id)
        .bind(new_limit)
        .bind(auth.user.id)
        .bind(previous.as_of)
        .execute(&mut *transaction)
        .await?;
    audit_with(
        &mut *transaction,
        auth.user.id,
        id,
        "quota.update",
        json!({"old_limit":previous.base_limit,"new_limit":new_limit,"used":updated.used}),
    )
    .await?;
    transaction.commit().await?;
    Ok(Json(updated.view()))
}

pub async fn grant(
    State(app): State<App>,
    auth: Auth,
    Path(id): Path<Uuid>,
    Json(body): Json<Value>,
) -> ApiResult<Json<Value>> {
    auth.user.admin()?;
    reject_unknown(&body, &["amount", "reason"])?;
    let amount = units(&body, "amount", 1)?;
    let reason = text(&body, "reason")?.trim();
    if reason.chars().count() > MAX_REASON_CHARS {
        return Err(ApiError::validation(format!(
            "原因不得超过 {MAX_REASON_CHARS} 个字符"
        )));
    }
    let mut transaction = app.pool.begin().await?;
    let previous = lock_current(&mut transaction, id, app.config.default_count_limit).await?;
    if previous.metering_mode != COUNT {
        return Err(metering_unsupported());
    }
    sqlx::query("INSERT INTO quota_grants(id,user_id,period_start,amount,reason,granted_by,created_at) VALUES($1,$2,$3,$4::bigint::integer,$5,$6,$7)")
        .bind(Uuid::new_v4())
        .bind(id)
        .bind(previous.period_start)
        .bind(amount)
        .bind(reason)
        .bind(auth.user.id)
        .bind(previous.as_of)
        .execute(&mut *transaction)
        .await?;
    let old_limit = previous.limit();
    let updated = Quota {
        granted: previous.granted + amount,
        ..previous
    };
    audit_with(
        &mut *transaction,
        auth.user.id,
        id,
        "quota.grant",
        json!({"amount":amount,"reason":reason,"old_limit":old_limit,"new_limit":updated.limit()}),
    )
    .await?;
    transaction.commit().await?;
    Ok(Json(updated.view()))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn quota(metering_mode: &str, used: i64) -> Quota {
        Quota {
            metering_mode: metering_mode.into(),
            base_limit: 10,
            granted: 5,
            used,
            as_of: DateTime::UNIX_EPOCH,
            period_start: DateTime::UNIX_EPOCH,
            resets_at: DateTime::UNIX_EPOCH,
        }
    }

    #[test]
    fn grants_extend_the_effective_limit_only() {
        let view = quota(COUNT, 12).view();
        assert_eq!(view["limit"], 15);
        assert_eq!(view["base_limit"], 10);
        assert!(quota(COUNT, 14).ensure_available().is_ok());
    }

    #[test]
    fn exhausted_quota_reports_reset_details() {
        let error = quota(COUNT, 15).ensure_available().unwrap_err();
        assert_eq!(error.status, StatusCode::TOO_MANY_REQUESTS);
        assert_eq!(error.code, "QUOTA_COUNT_EXCEEDED");
        assert!(error.details.unwrap()["resets_at"].is_string());
    }

    #[test]
    fn token_metering_is_never_treated_as_count() {
        let error = quota("tokens", 0).ensure_available().unwrap_err();
        assert_eq!(error.status, StatusCode::NOT_IMPLEMENTED);
        assert!(error.details.unwrap()["used"].is_null());
    }

    #[test]
    fn units_reject_out_of_range_and_fractional_values() {
        for value in [
            json!(0),
            json!(-1),
            json!(1.5),
            json!("3"),
            json!(MAX_UNITS + 1),
        ] {
            assert!(units(&json!({"amount":value}), "amount", 1).is_err());
        }
        assert_eq!(units(&json!({"amount":3}), "amount", 1).unwrap(), 3);
    }
}
