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
    sync_file(&file, path)?;
    sync_ancestors(path.parent().filter(|p| !p.as_os_str().is_empty()).unwrap_or(Path::new(".")))?;
    Ok(())
}

// Callers own directory creation. Sync through the root so newly created caller
// parents are covered too; requires a trusted, stable filesystem with directory fsync.
fn sync_file(file: &std::fs::File, path: &Path) -> std::io::Result<()> {
    #[cfg(test)]
    controls::sync_point(path)?;
    let _ = path;
    file.sync_all()?;
    #[cfg(test)]
    controls::event(&format!("synced:{}", path.display()));
    Ok(())
}

fn sync_ancestors(directory: &Path) -> Result<()> {
    let directory = directory.canonicalize()?;
    for parent in directory.ancestors() {
        sync_file(&std::fs::File::open(parent)?, parent)?;
    }
    Ok(())
}

#[cfg(unix)]
struct OwnedGroup {
    child: Child,
    armed: bool,
}
#[cfg(unix)]
impl OwnedGroup {
    // Exclusive reaper required: no SIGCHLD auto-reap or concurrent waiters.
    fn exited(&mut self) -> Result<bool> {
        if !self.armed {
            return Err("Owned leader is no longer reserved".into());
        }
        loop {
            let mut info: libc::siginfo_t = unsafe { std::mem::zeroed() };
            let mut observe = || {
                let result = unsafe {
                    libc::waitid(libc::P_PID, self.child.id() as libc::id_t, &mut info,
                        libc::WEXITED | libc::WNOHANG | libc::WNOWAIT)
                };
                if result == 0 { Ok(unsafe { info.si_pid() } != 0) }
                else { Err(std::io::Error::last_os_error()) }
            };
            #[cfg(test)]
            let result = controls::observe(&mut observe);
            #[cfg(not(test))]
            let result = observe();
            let error = match result { Ok(exited) => return Ok(exited), Err(error) => error };
            if error.raw_os_error() == Some(libc::EINTR) {
                continue;
            }
            // Ownership cannot be established. In particular ECHILD must never
            // fall through to numeric signaling, including on Drop.
            self.armed = false;
            return Err(error.into());
        }
    }

    fn stop_and_reap(&mut self) -> Result<std::process::ExitStatus> {
        let stopped = self.kill();
        if !self.armed {
            return stopped.and_then(|_| Err("Owned leader reservation lost; refusing cleanup signal".into()));
        }
        #[cfg(test)]
        let status = if controls::failure() == Some(PathBuf::from("wait")) {
            Err(std::io::Error::other("injected wait failure"))
        } else { self.child.wait() };
        #[cfg(not(test))]
        let status = self.child.wait();
        // Disarm before propagating either error or touching stream/receipt I/O.
        self.armed = false;
        #[cfg(test)]
        if status.is_ok() { controls::event("reap"); }
        let mut primary = None;
        reconcile(&mut primary, "signaling", stopped);
        let status = reconcile(&mut primary, "wait", status.map_err(Into::into));
        if let Some(error) = primary { return Err(error.into()); }
        Ok(status.expect("successful wait has status"))
    }

    fn kill(&mut self) -> Result<()> {
        self.exited()?; // Validate reservation on early-error/Drop paths as well.
        let pgid = i32::try_from(self.child.id())?;
        if pgid <= 1 || pgid == unsafe { libc::getpgrp() } {
            return Err("Refusing to kill an unowned process group".into());
        }
        #[cfg(test)]
        controls::event("signal");
        // CommandExt::process_group(0) established this child's private group.
        let signal_group = || {
            if unsafe { libc::kill(-pgid, libc::SIGKILL) } == 0 { Ok(()) }
            else { Err(std::io::Error::last_os_error()) }
        };
        #[cfg(test)]
        let group_result = if controls::failure() == Some(PathBuf::from("group-signal")) {
            Err(std::io::Error::other("injected group signal failure"))
        } else { signal_group() };
        #[cfg(not(test))]
        let group_result = signal_group();
        let group_error = if let Err(error) = group_result {
            (error.raw_os_error() != Some(libc::ESRCH)).then_some(error)
        } else {
            None
        };
        // Also terminate an owned leader that changed its own group, still unreaped,
        // even if group signaling failed. Preserve that failure for acceptance.
        let leader = self.child.kill();
        #[cfg(test)]
        if leader.is_ok() { controls::event("leader-killed"); }
        let mut primary = group_error.map(|error| format!("group signal: {error}"));
        reconcile(&mut primary, "owned leader signal", leader.map_err(Into::into));
        if let Some(error) = primary { return Err(error.into()); }
        Ok(())
    }
}
#[cfg(unix)]
impl Drop for OwnedGroup {
    fn drop(&mut self) {
        if self.armed {
            let _ = self.stop_and_reap();
        }
    }
}

// Keep the first failure and retain reconciliation/persistence failures as context.
fn reconcile<T>(primary: &mut Option<String>, context: &str, result: Result<T>) -> Option<T> {
    match result {
        Ok(value) => Some(value),
        Err(error) => {
            let detail = format!("{context}: {error}");
            if let Some(first) = primary { first.push_str(&format!("; secondary {detail}")); }
            else { *primary = Some(detail); }
            None
        }
    }
}

fn collect_readers(rx: &mpsc::Receiver<(usize, std::io::Result<()>)>, started: usize) -> Result<()> {
    let deadline = Instant::now() + Duration::from_secs(5);
    let mut failure = None;
    let mut completed = 0;
    for _ in 0..started {
        match rx.recv_timeout(deadline.saturating_duration_since(Instant::now())) {
            Ok((index, result)) => {
                completed += 1;
                #[cfg(test)]
                controls::ack(index);
                reconcile(&mut failure, &format!("raw reader {index}"), result.map_err(Into::into));
            }
            Err(error) => {
                reconcile::<()>(&mut failure, "unresolved raw writers (not quiescent)",
                    Err(format!("{}/{started} acknowledged: {error}", completed).into()));
                break;
            }
        }
    }
    if let Some(error) = failure { return Err(error.into()); }
    #[cfg(test)]
    controls::event("raw-durable");
    Ok(())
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
    sync_file(&out, &stdout)?;
    sync_file(&err, &stderr)?;
    sync_ancestors(directory)?;
    let start = Instant::now();
    #[cfg(test)]
    controls::event("spawn");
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
            let mut primary = Some(error.to_string());
            reconcile(&mut primary, "terminal persistence", save(
                &directory.join(format!("{label}-exit.json")),
                &json!({"exit_code":null,"timed_out":false,"exception":error.to_string(),"duration_seconds":start.elapsed().as_secs_f64(),"stdout_kind":"NoneType","stderr_kind":"NoneType","raw_before_decode":true}),
            ));
            return Err(primary.unwrap().into());
        }
    };
    let mut owned = OwnedGroup { child, armed: true };
    let mut primary = None;
    reconcile(&mut primary, "group persistence", save(
        &directory.join(format!("{label}-group.json")),
        &json!({"owned_pgid":owned.child.id(),"caller_pgid":unsafe {libc::getpgrp()},"escaped_sessions_outside_claim":true}),
    ));
    let (tx, rx) = mpsc::channel();
    let mut started = 0;
    let readers: Vec<(Option<Box<dyn Read + Send>>, std::fs::File)> = vec![
        (owned.child.stdout.take().map(|pipe| Box::new(pipe) as Box<dyn Read + Send>), out),
        (owned.child.stderr.take().map(|pipe| Box::new(pipe) as Box<dyn Read + Send>), err),
    ];
    for (index, (reader, mut file)) in readers.into_iter().enumerate() {
        let Some(mut reader) = reader else {
            reconcile::<()>(&mut primary, "reader setup", Err(format!("Missing pipe {index}").into()));
            continue;
        };
        let tx = tx.clone();
        #[cfg(test)]
        let sync_failure = controls::failure();
        let spawn_reader = || thread::Builder::new().spawn(move || {
            #[cfg(test)]
            controls::set_failure(sync_failure);
            let result = std::io::copy(&mut reader, &mut file)
                .and_then(|_| file.flush())
                .and_then(|_| {
                    #[cfg(test)]
                    controls::sync_point(Path::new("raw-complete"))?;
                    file.sync_all()
                });
            let _ = tx.send((index, result));
        });
        #[cfg(test)]
        let creation = if controls::failure() == Some(PathBuf::from(format!("reader-{index}"))) {
            drop(spawn_reader); // Drop unstarted pipe/file/tx as Builder would on failure.
            Err(std::io::Error::other("injected reader creation failure"))
        } else { spawn_reader() };
        #[cfg(not(test))]
        let creation = spawn_reader();
        if reconcile(&mut primary, &format!("reader {index} creation"), creation.map_err(Into::into)).is_some() {
            started += 1;
        }
    }
    drop(tx);
    let observed = (|| -> Result<_> {
        if primary.is_some() { return Ok(false); }
        loop {
            if owned.exited()? {
                return Ok(false);
            }
            if start.elapsed() >= Duration::from_secs(timeout_secs) {
                return Ok(true);
            }
            thread::sleep(Duration::from_millis(10));
        }
    })();
    // Terminate remaining inherited-group writers on ZERO, nonzero and exceptional completion.
    let stopped = owned.stop_and_reap();
    let timed_out = reconcile(&mut primary, "observation", observed).unwrap_or(false);
    let status = reconcile(&mut primary, "cleanup", stopped);
    reconcile(&mut primary, "stream reconciliation", collect_readers(&rx, started));
    let terminal = match primary {
        Some(error) => Err(error),
        None => Ok((status.expect("successful cleanup has status"), timed_out)),
    };
    let duration_seconds = start.elapsed().as_secs_f64();
    let (status, timed_out) = match terminal {
        Ok(value) => value,
        Err(error) => {
            let mut primary = Some(error.clone());
            reconcile(&mut primary, "terminal persistence", save(
                &directory.join(format!("{label}-exit.json")),
                &json!({"exit_code":null,"timed_out":false,"exception":error,"duration_seconds":duration_seconds,"stdout_kind":"bytes","stderr_kind":"bytes","raw_before_decode":true,"streams_complete":false}),
            ));
            return Err(primary.unwrap().into());
        }
    };
    save(
        &directory.join(format!("{label}-exit.json")),
        &json!({"exit_code":status.code(),"signal":status.signal(),"timed_out":timed_out,"duration_seconds":duration_seconds,"stdout_kind":"bytes","stderr_kind":"bytes","raw_before_decode":true,"streams_complete":true,"owned_pgid":owned.child.id()}),
    )?;
    #[cfg(test)]
    controls::event("return");
    Ok(Receipt {
        exit_code: status.code(),
        timed_out,
        duration_seconds,
        stdout,
        stderr,
    })
}

#[cfg(test)]
mod controls {
    use super::*;
    use std::cell::RefCell;
    thread_local! {
        static EVENTS: RefCell<Vec<String>> = const { RefCell::new(Vec::new()) };
        static FAIL: RefCell<Option<PathBuf>> = const { RefCell::new(None) };
        static RELEASE: RefCell<Option<mpsc::Sender<()>>> = const { RefCell::new(None) };
        static OBSERVE: RefCell<std::collections::VecDeque<std::io::Result<bool>>> = RefCell::new(std::collections::VecDeque::new());
    }
    pub(super) fn ack(index: usize) {
        event(&format!("raw-ack:{index}"));
        if index == 0 { RELEASE.with(|v| { if let Some(tx) = v.borrow_mut().take() { tx.send(()).unwrap(); } }); }
    }
    pub(super) fn observe(real: impl FnOnce() -> std::io::Result<bool>) -> std::io::Result<bool> {
        OBSERVE.with(|slot| slot.borrow_mut().pop_front()).unwrap_or_else(real)
    }
    pub(super) fn event(value: &str) {
        EVENTS.with(|events| events.borrow_mut().push(value.into()));
    }
    pub(super) fn sync_point(path: &Path) -> std::io::Result<()> {
        event(&format!("sync:{}", path.display()));
        if FAIL.with(|fail| fail.borrow().as_deref() == Some(path)) {
            return Err(std::io::Error::other("injected fsync failure"));
        }
        Ok(())
    }
    pub(super) fn failure() -> Option<PathBuf> {
        FAIL.with(|slot| slot.borrow().clone())
    }
    pub(super) fn set_failure(fail: Option<PathBuf>) {
        FAIL.with(|slot| *slot.borrow_mut() = fail);
    }
    fn reset(fail: Option<PathBuf>) {
        EVENTS.with(|events| events.borrow_mut().clear());
        set_failure(fail);
    }
    #[test]
    fn first_error_still_collects_delayed_durable_ack() {
        reset(None);
        let root = crate::tests::dir("delayed-ack");
        let (tx, rx) = mpsc::channel();
        tx.send((0, Err(std::io::Error::other("first stream failed")))).unwrap();
        let (release, gate) = mpsc::channel();
        RELEASE.with(|v| *v.borrow_mut() = Some(release));
        let writer = thread::Builder::new().spawn(move || {
            gate.recv_timeout(Duration::from_secs(2)).unwrap();
            let file = OpenOptions::new().write(true).create_new(true).open(root.join("raw")).unwrap();
            file.sync_all().unwrap();
            tx.send((1, Ok(()))).unwrap();
        }).unwrap();
        let error = collect_readers(&rx, 2).unwrap_err().to_string();
        writer.join().unwrap();
        assert!(error.contains("first stream failed"));
        EVENTS.with(|v| assert_eq!(&*v.borrow(), &["raw-ack:0", "raw-ack:1"]));
    }
    #[test]
    #[cfg(unix)]
    fn reader_creation_failures_reconcile_and_record_terminal() {
        for index in 0..2 {
            let root = crate::tests::dir("reader-creation");
            reset(Some(PathBuf::from(format!("reader-{index}"))));
            let error = capture(&root, &root, "case", &["/bin/sh".into(), "-c".into(), "printf out; printf err >&2".into()], 2).unwrap_err().to_string();
            assert!(error.contains(&format!("reader {index} creation")));
            assert!(root.join("case-group.json").exists());
            assert!(root.join("case-exit.json").exists());
            ordered_cleanup();
            EVENTS.with(|v| assert!(v.borrow().contains(&format!("raw-ack:{}", 1-index))));
            reset(None);
        }
    }
    #[test]
    #[cfg(unix)]
    fn primary_and_terminal_persistence_failures_survive() {
        let root = crate::tests::dir("primary-terminal");
        reset(Some(root.join("case-exit.json")));
        let error = capture(&root, &root, "case", &[root.join("absent").display().to_string()], 2).unwrap_err().to_string();
        assert!(error.contains("No such file") && error.contains("terminal persistence") && error.contains("injected fsync failure"));
        reset(None);
        let root = crate::tests::dir("postspawn-primary-terminal");
        // Exclusive group-file collision is primary; terminal fsync fails secondarily.
        std::fs::write(root.join("case-group.json"), b"preserved").unwrap();
        reset(Some(root.join("case-exit.json")));
        let error = capture(&root, &root, "case", &["/bin/sh".into(), "-c".into(), "exit 0".into()], 2).unwrap_err().to_string();
        assert!(error.contains("group persistence") && error.contains("terminal persistence") && error.contains("injected fsync failure"));
        ordered_cleanup();
        reset(None);
    }
    #[test]
    #[cfg(unix)]
    fn observation_interrupt_noevent_error_and_cleanup_disarm() {
        use std::os::unix::process::CommandExt;
        for errno in [libc::EIO, libc::ECHILD] {
            reset(None);
            let child = Command::new("/bin/sh").args(["-c", "exec sleep 30"]).process_group(0).spawn().unwrap();
            let mut owned = OwnedGroup { child, armed: true };
            OBSERVE.with(|v| v.borrow_mut().extend([Err(std::io::Error::from_raw_os_error(libc::EINTR)), Ok(false), Err(std::io::Error::from_raw_os_error(errno))]));
            assert!(!owned.exited().unwrap());
            assert!(owned.exited().is_err());
            assert!(!owned.armed);
            // Injection did not actually reap; clean only this still-owned child.
            owned.child.kill().unwrap();
            owned.child.wait().unwrap();
            drop(owned);
            EVENTS.with(|v| assert!(v.borrow().is_empty()));
        }
        for failure in ["group-signal", "wait"] {
            reset(Some(PathBuf::from(failure)));
            let child = Command::new("/bin/sh").args(["-c", "exec sleep 30"]).process_group(0).spawn().unwrap();
            let mut owned = OwnedGroup { child, armed: true };
            assert!(owned.stop_and_reap().is_err());
            assert!(!owned.armed);
            if failure == "wait" { owned.child.wait().unwrap(); } // Reap controlled injection only, never signal.
            let before = EVENTS.with(|v| v.borrow().clone());
            drop(owned);
            EVENTS.with(|v| { assert_eq!(*v.borrow(), before); assert!(v.borrow().contains(&"leader-killed".into())); });
        }
        reset(None);
    }
    #[test]
    fn unresolved_writer_is_not_quiescent() {
        reset(None);
        let (tx, rx) = mpsc::channel();
        tx.send((0, Err(std::io::Error::other("primary stream failure")))).unwrap();
        drop(tx);
        let error = collect_readers(&rx, 2).unwrap_err().to_string();
        assert!(error.contains("primary stream failure") && error.contains("unresolved raw writers (not quiescent)") && error.contains("1/2 acknowledged"));
    }
    #[test]
    #[cfg(unix)]
    fn readiness_failure_still_cleans_owned_child() {
        use std::os::{fd::AsRawFd, unix::process::CommandExt};
        reset(None);
        let child = Command::new("/bin/sh").args(["-c", "exec sleep 30"]).stdout(Stdio::piped()).process_group(0).spawn().unwrap();
        let mut owned = OwnedGroup { child, armed: true };
        let pipe = owned.child.stdout.take().unwrap();
        let mut poll = libc::pollfd { fd: pipe.as_raw_fd(), events: libc::POLLIN, revents: 0 };
        let ready = unsafe { libc::poll(&mut poll, 1, 20) };
        drop(owned); // Cleanup precedes assertion even if poll unexpectedly fails.
        assert_eq!(ready, 0);
        ordered_cleanup();
    }
    fn ordered_cleanup() {
        EVENTS.with(|events| {
            let events = events.borrow();
            let signal = events.iter().position(|v| v == "signal").unwrap();
            let reap = events.iter().position(|v| v == "reap").unwrap();
            assert!(signal < reap, "{events:?}");
            assert_eq!(events.iter().filter(|v| *v == "signal").count(), 1);
            assert_eq!(events.iter().filter(|v| *v == "reap").count(), 1);
        });
    }
    #[test]
    #[cfg(unix)]
    fn capture_sync_failures_before_spawn_and_after_reap() {
        for suffix in ["attempt.json", "stdout.bin", "stderr.bin", "group.json", "exit.json", "directory", "raw-complete"] {
            let root = crate::tests::dir("sync-failure");
            let failure = match suffix {
                "directory" => root.clone(),
                "raw-complete" => PathBuf::from("raw-complete"),
                _ => root.join(format!("case-{suffix}")),
            };
            reset(Some(failure));
            let result = capture(&root, &root, "case", &["/bin/sh".into(), "-c".into(), "printf out; printf err >&2".into()], 2);
            assert!(result.is_err());
            if matches!(suffix, "group.json" | "exit.json" | "raw-complete") {
                ordered_cleanup(); // Includes Drop after the propagated persistence error.
            } else {
                EVENTS.with(|events| assert!(!events.borrow().iter().any(|v| v == "spawn")));
            }
            reset(None);
        }
    }
    #[test]
    #[cfg(unix)]
    fn owned_drop_and_unexpected_echild_never_signal_after_reap() {
        use std::os::unix::process::CommandExt;
        reset(None);
        let child = Command::new("/bin/sh").args(["-c", "exec sleep 30"]).process_group(0).spawn().unwrap();
        drop(OwnedGroup { child, armed: true });
        ordered_cleanup();
        reset(None);
        let mut child = Command::new("/bin/sh").args(["-c", "exit 0"]).process_group(0).spawn().unwrap();
        child.wait().unwrap(); // Deliberate owned-child unexpected reap, never a foreign PID.
        let mut owned = OwnedGroup { child, armed: true };
        assert!(owned.kill().is_err());
        assert!(!owned.armed);
        drop(owned);
        EVENTS.with(|events| assert!(events.borrow().is_empty()));
    }
    #[test]
    #[cfg(unix)]
    fn owned_leader_changed_group_is_still_killed_before_reap() {
        use std::os::unix::process::CommandExt;
        reset(None);
        let caller_group = unsafe { libc::getpgrp() };
        let mut command = Command::new("/bin/sh");
        command.args(["-c", "printf ready; exec sleep 30"])
            .stdout(Stdio::piped()).process_group(0);
        // Move only this new owned child; never signal the caller's group.
        unsafe {
            command.pre_exec(move || {
                if libc::setpgid(0, caller_group) != 0 {
                    return Err(std::io::Error::last_os_error());
                }
                Ok(())
            });
        }
        let mut owned = OwnedGroup { child: command.spawn().unwrap(), armed: true };
        use std::os::fd::AsRawFd;
        let mut pipe = owned.child.stdout.take().unwrap();
        let mut poll = libc::pollfd { fd: pipe.as_raw_fd(), events: libc::POLLIN, revents: 0 };
        assert_eq!(unsafe { libc::poll(&mut poll, 1, 2000) }, 1);
        assert_ne!(unsafe { libc::fcntl(pipe.as_raw_fd(), libc::F_SETFL, libc::O_NONBLOCK) }, -1);
        let mut ready = [0; 5];
        pipe.read_exact(&mut ready).unwrap();
        assert_eq!(&ready, b"ready");
        assert!(owned.stop_and_reap().unwrap().code().is_none());
        drop(owned);
        ordered_cleanup();
    }
    #[test]
    #[cfg(unix)]
    fn capture_ready_inherited_streams_cleanup_and_durability_order() {
        for (code, hang) in [(0, false), (17, false), (0, true)] {
            let parent = crate::tests::dir("ready-writers");
            let root = parent.join("new-parent/receipts");
            std::fs::create_dir_all(&root).unwrap();
            reset(None);
            // Writer reports readiness on BOTH pipes before leader may exit.
            let body = format!("(printf out; printf err >&2; : > ready; exec sleep 30) & while [ ! -f ready ]; do :; done; {}", if hang { "wait".into() } else { format!("exit {code}") });
            let receipt = capture(&root, &root, "case", &["/bin/sh".into(), "-c".into(), body], 1).unwrap();
            assert_eq!(receipt.timed_out, hang);
            if !hang { assert_eq!(receipt.exit_code, Some(code)); }
            assert_eq!(std::fs::read(receipt.stdout).unwrap(), b"out");
            assert_eq!(std::fs::read(receipt.stderr).unwrap(), b"err");
            assert!(receipt.duration_seconds < 6.0);
            ordered_cleanup();
            EVENTS.with(|events| {
                let events = events.borrow();
                let spawn = events.iter().position(|v| v == "spawn").unwrap();
                for directory in [root.as_path(), root.parent().unwrap(), parent.as_path()] {
                    let sync = format!("sync:{}", directory.display());
                    assert!(events.iter().position(|v| v == &sync).unwrap() < spawn);
                }
                let group = format!("sync:{}", root.join("case-group.json").display());
                assert!(events.iter().position(|v| v == &group).unwrap() < events.iter().position(|v| v == "signal").unwrap());
                for suffix in ["attempt.json", "stdout.bin", "stderr.bin"] {
                    let sync = format!("sync:{}", root.join(format!("case-{suffix}")).display());
                    assert!(events.iter().position(|v| v == &sync).unwrap() < spawn);
                }
                let terminal = format!("sync:{}", root.join("case-exit.json").display());
                let terminal = events.iter().position(|v| v == &terminal).unwrap();
                assert!(events.iter().position(|v| v == "reap").unwrap() < terminal);
                assert!(events.iter().position(|v| v == "raw-durable").unwrap() < terminal);
                for index in 0..2 {
                    assert!(events.iter().position(|v| v == &format!("raw-ack:{index}")).unwrap() < terminal);
                }
                let returned = events.iter().position(|v| v == "return").unwrap();
                let file_done = events.iter().position(|v| v == &format!("synced:{}", root.join("case-exit.json").display())).unwrap();
                let dir_done = events.iter().rposition(|v| v == &format!("synced:{}", root.display())).unwrap();
                assert!(terminal < file_done && file_done < dir_done && dir_done < returned);
            });
        }
    }
}
