//! Check directory uniqueness and agreement between local and central ZIP headers.
use crate::Result;
use std::io::{Read, Seek};
use zip::ZipArchive;

fn integer(bytes: &[u8], offset: usize, width: usize) -> Result<u64> {
    let slice = bytes
        .get(offset..offset.checked_add(width).ok_or("ZIP offset overflow")?)
        .ok_or("Truncated ZIP directory")?;
    Ok(slice
        .iter()
        .enumerate()
        .fold(0, |n, (i, b)| n | ((*b as u64) << (8 * i))))
}

pub fn unique<R: Read + Seek>(bytes: &[u8], zip: &mut ZipArchive<R>) -> Result<()> {
    let end = (bytes.len().saturating_sub(65_557)..bytes.len().saturating_sub(21))
        .rev()
        .find(|&i| {
            bytes.get(i..i + 4) == Some(b"PK\x05\x06")
                && integer(bytes, i + 20, 2).is_ok_and(|n| i + 22 + n as usize == bytes.len())
        })
        .ok_or("Missing final ZIP end record")?;
    if integer(bytes, end + 4, 2)? != 0 || integer(bytes, end + 6, 2)? != 0 {
        return Err("Multi-disk ZIP is unsupported".into());
    }
    let mut count = integer(bytes, end + 10, 2)?;
    let mut directory = integer(bytes, end + 16, 4)?;
    if count == 0xffff || directory == 0xffff_ffff || integer(bytes, end + 12, 4)? == 0xffff_ffff {
        let locator = end.checked_sub(20).ok_or("Missing ZIP64 locator")?;
        if bytes.get(locator..locator + 4) != Some(b"PK\x06\x07")
            || integer(bytes, locator + 4, 4)? != 0
            || integer(bytes, locator + 16, 4)? != 1
        {
            return Err("Invalid ZIP64 locator".into());
        }
        let record = usize::try_from(
            integer(bytes, locator + 8, 8)?
                .checked_add(zip.offset())
                .ok_or("ZIP64 offset overflow")?,
        )?;
        if record > bytes.len().saturating_sub(56) {
            return Err("Truncated ZIP64 record".into());
        }
        if bytes.get(record..record + 4) != Some(b"PK\x06\x06")
            || integer(bytes, record + 16, 4)? != 0
            || integer(bytes, record + 20, 4)? != 0
        {
            return Err("Invalid ZIP64 record".into());
        }
        count = integer(bytes, record + 32, 8)?;
        if integer(bytes, record + 24, 8)? != count {
            return Err("ZIP64 directory count mismatch".into());
        }
        directory = integer(bytes, record + 48, 8)?;
    } else if integer(bytes, end + 8, 2)? != count {
        return Err("ZIP directory count mismatch".into());
    }
    if directory.checked_add(zip.offset()) != Some(zip.central_directory_start())
        || count != zip.len() as u64
    {
        return Err("Duplicate ZIP names or inconsistent central directory".into());
    }
    zip.validate_header_consistency()?;
    Ok(())
}
