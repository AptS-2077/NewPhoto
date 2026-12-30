//! Once-per-result lossy WebP, independent of the PNG gallery thumbnail.
use anyhow::{Context, Result, ensure};
use image::{DynamicImage, GenericImageView, imageops::FilterType};
use serde::Deserialize;
use std::path::Path;

#[derive(Clone, Debug, Deserialize)]
#[serde(default, deny_unknown_fields)]
pub struct Preview {
    pub enabled: bool,
    format: String,
    max_width: u32,
    max_height: u32,
    quality: u8,
    min_quality: u8,
    target_size_kb: usize,
}

impl Default for Preview {
    fn default() -> Self {
        Self {
            enabled: true,
            format: "webp".into(),
            max_width: 1280,
            max_height: 1280,
            quality: 75,
            min_quality: 40,
            target_size_kb: 200,
        }
    }
}

impl Preview {
    pub fn load(path: &Path) -> Result<Self> {
        #[derive(Deserialize)]
        struct File {
            image: Image,
        }
        #[derive(Deserialize)]
        struct Image {
            preview: Preview,
        }
        let text =
            std::fs::read_to_string(path).with_context(|| format!("read {}", path.display()))?;
        let cfg = toml::from_str::<File>(&text)?.image.preview;
        ensure!(cfg.format == "webp", "image.preview.format must be webp");
        ensure!(
            (1..=4096).contains(&cfg.max_width) && (1..=4096).contains(&cfg.max_height),
            "image.preview dimensions must be 1..=4096"
        );
        ensure!(
            cfg.min_quality > 0 && cfg.min_quality <= cfg.quality && cfg.quality <= 100,
            "image.preview requires 1 <= min_quality <= quality <= 100"
        );
        ensure!(
            (1..=25600).contains(&cfg.target_size_kb),
            "image.preview.target_size_kb must be 1..=25600"
        );
        Ok(cfg)
    }

    // At most five encodes at the initial resolution, then five smaller sizes.
    // Alpha is lossless in WebP, so reducing quality alone may not be enough.
    pub fn encode(&self, image: &DynamicImage) -> Result<Vec<u8>> {
        let (w, h) = image.dimensions();
        let mut frame = if w > self.max_width || h > self.max_height {
            image
                .resize(self.max_width, self.max_height, FilterType::Triangle)
                .into_rgba8()
        } else {
            image.to_rgba8()
        };
        let mut quality = self.quality;
        let step = (quality - self.min_quality).div_ceil(4).max(1);
        let mut best = Vec::new();
        for attempt in 0..10 {
            let (width, height) = frame.dimensions();
            let bytes = webp::Encoder::from_rgba(frame.as_raw(), width, height)
                .encode_simple(false, f32::from(quality))
                .map_err(|error| anyhow::anyhow!("WebP encode failed: {error:?}"))?;
            if bytes.len() <= self.target_size_kb * 1024 {
                return Ok(bytes.to_vec());
            }
            if best.is_empty() || bytes.len() < best.len() {
                best = bytes.to_vec();
            }
            if quality > self.min_quality {
                quality = quality.saturating_sub(step).max(self.min_quality);
                continue;
            }
            let edge = width.max(height);
            if edge <= 256 || attempt == 9 {
                break;
            }
            let next = (edge * 2 / 3).max(256);
            // Always resize from the source, not a previously resampled frame.
            frame = image.resize(next, next, FilterType::Triangle).into_rgba8();
        }
        Ok(best)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use image::{ImageFormat, Rgba, RgbaImage};

    #[test]
    fn defaults_and_config_validation() {
        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join("config.toml");
        for options in [
            "format='png'",
            "quality=39",
            "min_quality=0",
            "max_height=0",
            "target_size_kb=0",
            "max_width=4097",
            "qualty=50",
        ] {
            std::fs::write(&path, format!("[image.preview]\n{options}")).unwrap();
            assert!(Preview::load(&path).is_err(), "{options}");
        }
        std::fs::write(&path, "[image.preview]\nenabled=false\nmax_width=640").unwrap();
        let cfg = Preview::load(&path).unwrap();
        assert!(!cfg.enabled);
        assert_eq!(
            (
                cfg.max_width,
                cfg.max_height,
                cfg.quality,
                cfg.min_quality,
                cfg.target_size_kb
            ),
            (640, 1280, 75, 40, 200)
        );
    }

    #[test]
    fn webp_fits_without_upscaling_or_mutating_alpha_source() {
        for (w, h, expected) in [
            (25, 15, (25, 15)),
            (2400, 1200, (1280, 640)),
            (1000, 2000, (640, 1280)),
        ] {
            let src =
                DynamicImage::ImageRgba8(RgbaImage::from_pixel(w, h, Rgba([15, 100, 200, 124])));
            let bytes = Preview::default().encode(&src).unwrap();
            assert_eq!(image::guess_format(&bytes).unwrap(), ImageFormat::WebP);
            let decoded = image::load_from_memory(&bytes).unwrap();
            assert_eq!(decoded.dimensions(), expected);
            assert_eq!(decoded.get_pixel(0, 0)[3], 124);
            assert_eq!(src.dimensions(), (w, h));
        }
    }

    #[test]
    fn noisy_results_reduce_quality_then_resolution_and_stop_at_floor() {
        let mut n = 7u32;
        let src = DynamicImage::ImageRgba8(RgbaImage::from_fn(1280, 640, |_, _| {
            n = n.wrapping_mul(1664525).wrapping_add(1013904223);
            let [_, r, g, b] = n.to_le_bytes();
            Rgba([r, g, b, 255])
        }));
        let cfg = Preview::default();
        let first = webp::Encoder::from_rgba(src.as_bytes(), 1280, 640).encode(75.0);
        let low = webp::Encoder::from_rgba(src.as_bytes(), 1280, 640).encode(40.0);
        let goal = (first.len() + low.len()) / 2048;
        let same = Preview {
            target_size_kb: goal,
            ..cfg.clone()
        }
        .encode(&src)
        .unwrap();
        assert!(same.len() <= goal * 1024 && same.len() < first.len());
        assert_eq!(
            image::load_from_memory(&same).unwrap().dimensions(),
            (1280, 640)
        );
        let bytes = cfg.encode(&src).unwrap();
        assert!(bytes.len() <= 200 * 1024);
        let (w, h) = image::load_from_memory(&bytes).unwrap().dimensions();
        assert!(w < 1280 && w.abs_diff(h * 2) <= 1);
        let limited = Preview {
            target_size_kb: 1,
            min_quality: 75,
            ..cfg
        }
        .encode(&src)
        .unwrap();
        assert_eq!(
            image::load_from_memory(&limited).unwrap().dimensions(),
            (256, 128)
        );
    }
}
