//! Raw streaming capture with exclusive receipts and bounded owned-group cleanup.
use crate::Result;
use serde_json::json;
use std::{
    fs::OpenOptions,
    io::{Read, Write},
    path::{Path, PathBuf},
    process::{Child, Command, Stdio},
    sync::mpsc,
    thread,
    time::{Duration, Instant},
};

#[derive(Debug)]
pub struct Receipt {
    pub exit_code: Option<i32>,
    pub timed_out: bool,
    pub duration_seconds: f64,
    pub stdout: PathBuf,
    pub stderr: PathBuf,
}

pub fn save(path: &Path, value: &serde_json::Value) -> Result<()> {
    let mut file = OpenOptions::new().write(true).create_new(true).open(path)?;
    serde_json::to_writer_pretty(&mut file, value)?;
    file.write_all(b"\n")?;
    Ok(())
}

#[cfg(unix)]
struct OwnedGroup {
    child: Child,
    armed: bool,
}
#[cfg(unix)]
impl OwnedGroup {
    fn kill(&mut self) -> Result<()> {
        let pgid = i32::try_from(self.child.id())?;
        if pgid <= 1 || pgid == unsafe { libc::getpgrp() } {
            return Err("Refusing to kill an unowned process group".into());
        }
        // CommandExt::process_group(0) established this child's private group.
        if unsafe { libc::kill(-pgid, libc::SIGKILL) } != 0 {
            let error = std::io::Error::last_os_error();
            if error.raw_os_error() != Some(libc::ESRCH) {
                return Err(error.into());
            }
        }
        let _ = self.child.kill(); // Also terminate an owned leader that changed its own group.
        Ok(())
    }
}
#[cfg(unix)]
impl Drop for OwnedGroup {
    fn drop(&mut self) {
        if self.armed {
            let _ = self.kill();
            let _ = self.child.wait();
        }
    }
}

pub fn capture(
    cwd: &Path,
    directory: &Path,
    label: &str,
    argv: &[String],
    timeout_secs: u64,
) -> Result<Receipt> {
    capture_with_env(cwd, directory, label, argv, timeout_secs, &[])
}

#[cfg(not(unix))]
pub fn capture_with_env(
    _: &Path,
    _: &Path,
    _: &str,
    _: &[String],
    _: u64,
    _: &[(String, String)],
) -> Result<Receipt> {
    Err("Owned process-group capture currently requires Unix".into())
}

#[cfg(unix)]
pub fn capture_with_env(
    cwd: &Path,
    directory: &Path,
    label: &str,
    argv: &[String],
    timeout_secs: u64,
    env: &[(String, String)],
) -> Result<Receipt> {
    use std::os::unix::process::{CommandExt, ExitStatusExt};
    if label.is_empty()
        || !label
            .bytes()
            .all(|b| b.is_ascii_alphanumeric() || b"-_.".contains(&b))
        || label == "."
        || label == ".."
    {
        return Err("Unsafe capture label".into());
    }
    if argv.is_empty() || timeout_secs == 0 {
        return Err("A command and positive finite timeout are required".into());
    }
    save(
        &directory.join(format!("{label}-attempt.json")),
        &json!({"command":argv,"cwd":cwd,"timeout_seconds":timeout_secs,"automatic_retry":false,"owned_process_group":true,"post_termination_drain_seconds":5}),
    )?;
    let stdout = directory.join(format!("{label}-stdout.bin"));
    let stderr = directory.join(format!("{label}-stderr.bin"));
    let exclusive = |p: &Path| OpenOptions::new().write(true).create_new(true).open(p);
    let out = exclusive(&stdout)?;
    let err = exclusive(&stderr)?;
    let start = Instant::now();
    let spawned = Command::new(&argv[0])
        .args(&argv[1..])
        .current_dir(cwd)
        .envs(env.iter().map(|(k, v)| (k, v)))
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped())
        .process_group(0)
        .spawn();
    let child = match spawned {
        Ok(child) => child,
        Err(error) => {
            save(
                &directory.join(format!("{label}-exit.json")),
                &json!({"exit_code":null,"timed_out":false,"exception":error.to_string(),"duration_seconds":start.elapsed().as_secs_f64(),"stdout_kind":"NoneType","stderr_kind":"NoneType","raw_before_decode":true}),
            )?;
            return Err(error.into());
        }
    };
    let mut owned = OwnedGroup { child, armed: true };
    let (tx, rx) = mpsc::channel();
    let readers: Vec<(Box<dyn Read + Send>, std::fs::File)> = vec![
        (
            Box::new(owned.child.stdout.take().ok_or("Missing stdout pipe")?),
            out,
        ),
        (
            Box::new(owned.child.stderr.take().ok_or("Missing stderr pipe")?),
            err,
        ),
    ];
    for (mut reader, mut file) in readers {
        let tx = tx.clone();
        thread::spawn(move || {
            let result = std::io::copy(&mut reader, &mut file).and_then(|_| file.flush());
            let _ = tx.send(result);
        });
    }
    drop(tx);
    let observed = (|| -> Result<_> {
        save(
            &directory.join(format!("{label}-group.json")),
            &json!({"owned_pgid":owned.child.id(),"caller_pgid":unsafe {libc::getpgrp()},"escaped_sessions_outside_claim":true}),
        )?;
        loop {
            if let Some(status) = owned.child.try_wait()? {
                return Ok((status, false));
            }
            if start.elapsed() >= Duration::from_secs(timeout_secs) {
                owned.kill()?;
                return Ok((owned.child.wait()?, true));
            }
            thread::sleep(Duration::from_millis(10));
        }
    })();
    // Terminate remaining inherited-group writers on ZERO, nonzero and exceptional completion.
    let stopped = owned.kill();
    let _ = owned.child.wait();
    let drain_start = Instant::now();
    let drained = (|| -> Result<()> {
        for _ in 0..2 {
            let remaining = Duration::from_secs(5).saturating_sub(drain_start.elapsed());
            rx.recv_timeout(remaining)
                .map_err(|e| format!("Raw stream drain failed: {e}"))??;
        }
        Ok(())
    })();
    let terminal = observed.and_then(|v| {
        stopped?;
        drained?;
        Ok(v)
    });
    let duration_seconds = start.elapsed().as_secs_f64();
    let (status, timed_out) = match terminal {
        Ok(value) => value,
        Err(error) => {
            save(
                &directory.join(format!("{label}-exit.json")),
                &json!({"exit_code":null,"timed_out":false,"exception":error.to_string(),"duration_seconds":duration_seconds,"stdout_kind":"bytes","stderr_kind":"bytes","raw_before_decode":true,"streams_complete":false}),
            )?;
            return Err(error);
        }
    };
    save(
        &directory.join(format!("{label}-exit.json")),
        &json!({"exit_code":status.code(),"signal":status.signal(),"timed_out":timed_out,"duration_seconds":duration_seconds,"stdout_kind":"bytes","stderr_kind":"bytes","raw_before_decode":true,"streams_complete":true,"owned_pgid":owned.child.id()}),
    )?;
    owned.armed = false;
    Ok(Receipt {
        exit_code: status.code(),
        timed_out,
        duration_seconds,
        stdout,
        stderr,
    })
}
