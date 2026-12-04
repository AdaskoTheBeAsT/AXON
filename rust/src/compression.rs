//! Built-in Zstandard (`zstd`) and GZip (`flate2`) wire compression helpers,
//! 100% wire-compatible with .NET 11 `AxonCompression` and `AxonBinarySerializer` v3 frames.

use crate::error::{AxonError, Result};
use crate::types::CompressionAlgorithm;

/// Compresses raw bytes using the selected [`CompressionAlgorithm`].
pub fn compress(data: &[u8], algorithm: CompressionAlgorithm, quality: i32) -> Result<Vec<u8>> {
    match algorithm {
        CompressionAlgorithm::None => Ok(data.to_vec()),
        CompressionAlgorithm::Zstandard => compress_zstd(data, quality),
        CompressionAlgorithm::GZip => compress_gzip(data, quality),
        CompressionAlgorithm::Brotli => Err(AxonError::Compression(
            "Brotli compression is not enabled in this build; use Zstandard or GZip".to_string(),
        )),
    }
}

/// Decompresses bytes compressed with the selected [`CompressionAlgorithm`].
pub fn decompress(data: &[u8], algorithm: CompressionAlgorithm) -> Result<Vec<u8>> {
    match algorithm {
        CompressionAlgorithm::None => Ok(data.to_vec()),
        CompressionAlgorithm::Zstandard => decompress_zstd(data),
        CompressionAlgorithm::GZip => decompress_gzip(data),
        CompressionAlgorithm::Brotli => Err(AxonError::Compression(
            "Brotli decompression is not enabled in this build".to_string(),
        )),
    }
}

/// Compresses bytes using Zstandard (default quality 3 matches .NET 11 `ZstandardEncoder`).
#[cfg(feature = "zstd")]
pub fn compress_zstd(data: &[u8], level: i32) -> Result<Vec<u8>> {
    zstd::bulk::compress(data, level).map_err(|e| AxonError::Compression(e.to_string()))
}

#[cfg(not(feature = "zstd"))]
pub fn compress_zstd(_data: &[u8], _level: i32) -> Result<Vec<u8>> {
    Err(AxonError::Compression(
        "Enable the `zstd` Cargo feature to use Zstandard compression".to_string(),
    ))
}

/// Decompresses a Zstandard frame (supports both known and streaming content sizes).
#[cfg(feature = "zstd")]
pub fn decompress_zstd(data: &[u8]) -> Result<Vec<u8>> {
    let mut decoder =
        zstd::stream::read::Decoder::new(data).map_err(|e| AxonError::Compression(e.to_string()))?;
    let mut out = Vec::with_capacity(data.len().saturating_mul(4));
    std::io::Read::read_to_end(&mut decoder, &mut out)
        .map_err(|e| AxonError::Compression(e.to_string()))?;
    Ok(out)
}

#[cfg(not(feature = "zstd"))]
pub fn decompress_zstd(_data: &[u8]) -> Result<Vec<u8>> {
    Err(AxonError::Compression(
        "Enable the `zstd` Cargo feature to use Zstandard decompression".to_string(),
    ))
}

/// Trains a reusable Zstandard dictionary from representative AXON payload samples.
#[cfg(feature = "zstd")]
pub fn train_zstd_dictionary<S: AsRef<[u8]>>(samples: &[S], max_dict_size: usize) -> Result<Vec<u8>> {
    zstd::dict::from_samples(samples, max_dict_size)
        .map_err(|e| AxonError::Compression(e.to_string()))
}

/// Compresses bytes using a pre-trained Zstandard dictionary.
#[cfg(feature = "zstd")]
pub fn compress_zstd_with_dict(data: &[u8], dictionary: &[u8], level: i32) -> Result<Vec<u8>> {
    let mut comp = zstd::bulk::Compressor::with_dictionary(level, dictionary)
        .map_err(|e| AxonError::Compression(e.to_string()))?;
    comp.compress(data)
        .map_err(|e| AxonError::Compression(e.to_string()))
}

/// Decompresses bytes using a pre-trained Zstandard dictionary.
#[cfg(feature = "zstd")]
pub fn decompress_zstd_with_dict(data: &[u8], dictionary: &[u8]) -> Result<Vec<u8>> {
    let mut decoder = zstd::stream::read::Decoder::with_dictionary(data, dictionary)
        .map_err(|e| AxonError::Compression(e.to_string()))?;
    let mut out = Vec::with_capacity(data.len().saturating_mul(4));
    std::io::Read::read_to_end(&mut decoder, &mut out)
        .map_err(|e| AxonError::Compression(e.to_string()))?;
    Ok(out)
}

/// Compresses bytes using GZip.
#[cfg(feature = "gzip")]
pub fn compress_gzip(data: &[u8], level: i32) -> Result<Vec<u8>> {
    use std::io::Write;
    let lvl = flate2::Compression::new(level.clamp(0, 9) as u32);
    let mut enc = flate2::write::GzEncoder::new(Vec::with_capacity(data.len() / 2), lvl);
    enc.write_all(data)
        .map_err(|e| AxonError::Compression(e.to_string()))?;
    enc.finish()
        .map_err(|e| AxonError::Compression(e.to_string()))
}

#[cfg(not(feature = "gzip"))]
pub fn compress_gzip(_data: &[u8], _level: i32) -> Result<Vec<u8>> {
    Err(AxonError::Compression(
        "Enable the `gzip` Cargo feature to use GZip compression".to_string(),
    ))
}

/// Decompresses GZip bytes.
#[cfg(feature = "gzip")]
pub fn decompress_gzip(data: &[u8]) -> Result<Vec<u8>> {
    let mut dec = flate2::read::GzDecoder::new(data);
    let mut out = Vec::with_capacity(data.len().saturating_mul(4));
    std::io::Read::read_to_end(&mut dec, &mut out)
        .map_err(|e| AxonError::Compression(e.to_string()))?;
    Ok(out)
}

#[cfg(not(feature = "gzip"))]
pub fn decompress_gzip(_data: &[u8]) -> Result<Vec<u8>> {
    Err(AxonError::Compression(
        "Enable the `gzip` Cargo feature to use GZip decompression".to_string(),
    ))
}
