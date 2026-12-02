//! Safe ownership around the Windows desktop CRT filesystem conversions.

#![cfg(all(windows, target_env = "msvc", target_vendor = "pc"))]

use std::{
    ffi::{CStr, OsStr, OsString, c_char, c_void},
    os::windows::ffi::{OsStrExt, OsStringExt},
    ptr, slice,
};

const CP_ACP: u32 = 0;
const CP_OEMCP: u32 = 1;
const CP_UTF8: u32 = 65001;
const CP_GB18030: u32 = 54936;
const MB_ERR_INVALID_CHARS: u32 = 0x0008;
const WC_ERR_INVALID_CHARS: u32 = 0x0080;
const WC_NO_BEST_FIT_CHARS: u32 = 0x0400;
const ERROR_INVALID_FLAGS: u32 = 1004;
const ERROR_NO_UNICODE_TRANSLATION: u32 = 1113;

// Keep these in the selected MSVC CRT, including its locale and environment.
unsafe extern "C" {
    fn ___lc_codepage_func() -> u32;
    fn _dupenv_s(output: *mut *mut c_char, count: *mut usize, name: *const c_char) -> i32;
    fn free(buffer: *mut c_void);
}

#[link(name = "kernel32")]
unsafe extern "system" {
    fn AreFileApisANSI() -> i32;
    fn GetLastError() -> u32;
    fn MultiByteToWideChar(
        page: u32,
        flags: u32,
        input: *const u8,
        input_size: i32,
        output: *mut u16,
        output_size: i32,
    ) -> i32;
    fn WideCharToMultiByte(
        page: u32,
        flags: u32,
        input: *const u16,
        input_size: i32,
        output: *mut u8,
        output_size: i32,
        default_character: *const u8,
        used_default_character: *mut i32,
    ) -> i32;
}

/// Failure before returning an owned path or environment value.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Error {
    /// Allocating the conversion buffer failed.
    Capacity,
    /// The input or output length cannot be represented by its native API.
    InvalidLength,
    /// The original Win32 conversion rejected the input.
    Conversion(u32),
}

fn filesystem_code_page() -> u32 {
    // SAFETY: Both functions take no arguments and read the actual CRT or process state.
    unsafe {
        if ___lc_codepage_func() == CP_UTF8 {
            CP_UTF8
        } else if AreFileApisANSI() == 0 {
            CP_OEMCP
        } else {
            CP_ACP
        }
    }
}

fn os_error() -> Error {
    // SAFETY: GetLastError takes no arguments and reads this thread's last error.
    Error::Conversion(unsafe { GetLastError() })
}

fn win32_length(length: usize) -> Result<i32, Error> {
    i32::try_from(length).map_err(|_| Error::InvalidLength)
}

fn reserved<T>(count: usize) -> Result<Vec<T>, Error> {
    let mut buffer = Vec::new();
    buffer
        .try_reserve_exact(count)
        .map_err(|_| Error::Capacity)?;
    Ok(buffer)
}

fn wide_to_narrow(page: u32, input: &[u16], output: &mut [u8]) -> Result<usize, Error> {
    let input_size = win32_length(input.len())?;
    let output_size = win32_length(output.len())?;
    let output = if output_size == 0 {
        ptr::null_mut()
    } else {
        output.as_mut_ptr()
    };
    let convert = |flags, used_default| {
        // SAFETY: The input and output are disjoint slices of the supplied lengths.
        // A null output with length zero requests a size. The optional BOOL is
        // either null or the caller's initialized, writable stack slot.
        let length = unsafe {
            WideCharToMultiByte(
                page,
                flags,
                input.as_ptr(),
                input_size,
                output,
                output_size,
                ptr::null(),
                used_default,
            )
        };
        if length == 0 {
            Err(os_error())
        } else {
            Ok(length as usize)
        }
    };
    let result = if matches!(page, CP_UTF8 | CP_GB18030) {
        convert(WC_ERR_INVALID_CHARS, ptr::null_mut())
    } else {
        let mut used_default = 0;
        let result = convert(WC_NO_BEST_FIT_CHARS, &mut used_default);
        if used_default != 0 {
            return Err(Error::Conversion(ERROR_NO_UNICODE_TRANSLATION));
        }
        result
    };
    match result {
        Err(Error::Conversion(ERROR_INVALID_FLAGS)) => convert(0, ptr::null_mut()),
        other => other,
    }
}

fn narrow_to_wide(page: u32, input: &[u8], output: &mut [u16]) -> Result<usize, Error> {
    let input_size = win32_length(input.len())?;
    let output_size = win32_length(output.len())?;
    let output = if output_size == 0 {
        ptr::null_mut()
    } else {
        output.as_mut_ptr()
    };
    // SAFETY: The input and output are disjoint slices of the supplied lengths.
    // A null output with length zero requests a size.
    let length = unsafe {
        MultiByteToWideChar(
            page,
            MB_ERR_INVALID_CHARS,
            input.as_ptr(),
            input_size,
            output,
            output_size,
        )
    };
    if length == 0 {
        Err(os_error())
    } else {
        Ok(length as usize)
    }
}

/// Convert an actual Windows path with the MSVC desktop filesystem policy.
pub fn encode(path: &OsStr) -> Result<Vec<u8>, Error> {
    if path.is_empty() {
        return Ok(Vec::new());
    }
    let length = path.encode_wide().count();
    win32_length(length)?;
    let mut wide = reserved(length)?;
    wide.extend(path.encode_wide());
    let page = filesystem_code_page();
    let length = wide_to_narrow(page, &wide, &mut [])?;
    let mut result = reserved(length)?;
    result.resize(length, 0);
    wide_to_narrow(page, &wide, &mut result)?;
    Ok(result)
}

/// Interpret an original narrow path using the current desktop CRT policy.
pub fn decode(bytes: &[u8]) -> Result<OsString, Error> {
    if bytes.is_empty() {
        return Ok(OsString::new());
    }
    let page = filesystem_code_page();
    let length = narrow_to_wide(page, bytes, &mut [])?;
    let mut wide = reserved(length)?;
    wide.resize(length, 0);
    narrow_to_wide(page, bytes, &mut wide)?;
    Ok(OsString::from_wide(&wide))
}

struct EnvironmentBuffer(*mut c_char);

impl Drop for EnvironmentBuffer {
    fn drop(&mut self) {
        // SAFETY: This is null or the sole original _dupenv_s allocation.
        unsafe { free(self.0.cast()) };
    }
}

/// Copy the selected nonempty environment value from the actual narrow CRT inventory.
pub fn narrow_environment(name: &CStr) -> Result<Option<Vec<u8>>, Error> {
    let mut value = ptr::null_mut();
    let mut length = 0;
    // SAFETY: The initialized output slots are writable and the name is NUL-terminated.
    let status = unsafe { _dupenv_s(&mut value, &mut length, name.as_ptr()) };
    let buffer = EnvironmentBuffer(value);
    if status != 0 || buffer.0.is_null() || length < 2 {
        return Ok(None);
    }
    if length > isize::MAX as usize {
        return Err(Error::InvalidLength);
    }
    // SAFETY: A successful _dupenv_s result owns length initialized bytes including
    // the trailing NUL. The RAII owner lives until the copy completes.
    let bytes = unsafe { slice::from_raw_parts(buffer.0.cast::<u8>(), length - 1) };
    if bytes[0] == 0 {
        return Ok(None);
    }
    let mut result = reserved(bytes.len())?;
    result.extend_from_slice(bytes);
    Ok(Some(result))
}
