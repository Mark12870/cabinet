use crate::x11;
use std::collections::HashSet;
use std::ffi::{OsStr, OsString};
use std::fs::File;
use std::io::{self, Read, Write};
use std::os::fd::OwnedFd;
use std::os::raw::{c_int, c_long, c_short, c_void};
use std::os::unix::ffi::{OsStrExt, OsStringExt};
use std::os::unix::fs::MetadataExt;
use std::os::unix::io::{AsRawFd, FromRawFd, RawFd};
use std::os::unix::net::{UnixListener, UnixStream};
use std::os::unix::process::{CommandExt, ExitStatusExt};
use std::path::{Path, PathBuf};
use std::process::{Command, Stdio};
use std::ptr;
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::{Arc, Mutex, Once, OnceLock, PoisonError};
use std::thread;
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

#[cfg(not(test))]
macro_rules! note {
    ($($arg:tt)*) => {{
        let _ = writeln!(io::stderr(), $($arg)*);
    }};
}

#[cfg(test)]
macro_rules! note {
    ($($arg:tt)*) => {{
        eprintln!($($arg)*);
    }};
}

const IDLE_GRACE: Duration = Duration::from_secs(10);
const HOST_GRACE: Duration = Duration::from_secs(3);
const LAUNCHER_GRACE: Duration = Duration::from_secs(3);
const START_TIMEOUT: Duration = Duration::from_secs(30);
pub(crate) const TICK: Duration = Duration::from_millis(20);
pub(crate) const WATCH: Duration = Duration::from_secs(1);
const ATTEMPTS: u32 = 3;
const YABRIDGE_HOST: &str = "yabridge-host";
const WINE_LOG_LIMIT: u64 = 4 << 20;

pub fn key(seed: &OsStr) -> String {
    let mut hash: u64 = 0xcbf2_9ce4_8422_2325;

    for byte in seed.as_bytes() {
        hash ^= u64::from(*byte);
        hash = hash.wrapping_mul(0x0000_0100_0000_01b3);
    }

    format!("cabinet-{hash:016x}")
}

pub fn socket_path(dir: &Path, key: &str) -> PathBuf {
    dir.join(format!("{key}.sock"))
}

pub fn lock_path(dir: &Path, key: &str) -> PathBuf {
    dir.join(format!("{key}.lock"))
}

pub fn busy_path(dir: &Path, key: &str) -> PathBuf {
    dir.join(format!("{key}.busy"))
}

pub fn apps_path(dir: &Path, key: &str) -> PathBuf {
    dir.join(format!("{key}.apps"))
}

pub fn change_path(dir: &Path, key: &str) -> PathBuf {
    dir.join(format!("{key}.change"))
}

pub fn record_path(dir: &Path, key: &str) -> PathBuf {
    dir.join(format!("{key}.session"))
}

pub fn log_path(dir: &Path, key: &str) -> PathBuf {
    dir.join(format!("{key}.log"))
}

pub fn paths(dir: &Path, key: &str) -> Vec<(&'static str, PathBuf)> {
    vec![
        ("socket", socket_path(dir, key)),
        ("lock", lock_path(dir, key)),
        ("busy", busy_path(dir, key)),
        ("apps", apps_path(dir, key)),
        ("change", change_path(dir, key)),
        ("record", record_path(dir, key)),
        ("log", log_path(dir, key)),
    ]
}

pub fn live(socket: &Path) -> bool {
    UnixStream::connect(socket).is_ok()
}

pub struct Busy(File);

fn whole_file(kind: c_short) -> FileLock {
    FileLock {
        kind,
        whence: SEEK_SET,
        start: 0,
        len: 0,
        pid: 0,
    }
}

impl Drop for Busy {
    fn drop(&mut self) {
        let mut done = whole_file(F_UNLCK);

        unsafe {
            fcntl(self.0.as_raw_fd(), F_SETLK, &mut done);
        }
    }
}

pub fn claim(path: &Path) -> Option<Busy> {
    lock(path, F_RDLCK)
}

fn lock(path: &Path, kind: c_short) -> Option<Busy> {
    let file = File::options()
        .create(true)
        .read(true)
        .write(true)
        .truncate(false)
        .open(path)
        .ok()?;
    let mut wanted = whole_file(kind);

    if unsafe { fcntl(file.as_raw_fd(), F_SETLK, &mut wanted) } == -1 {
        return None;
    }

    Some(Busy(file))
}

pub fn encode(argv: &[OsString]) -> Vec<u8> {
    let mut out = Vec::new();
    out.extend((argv.len() as u32).to_le_bytes());

    for argument in argv {
        push(&mut out, argument.as_bytes());
    }

    out
}

pub fn decode(bytes: &[u8]) -> Option<Vec<OsString>> {
    let mut cursor = 0;
    let count = take_u32(bytes, &mut cursor)?;
    let mut argv = Vec::new();

    for _ in 0..count {
        argv.push(take_os(bytes, &mut cursor)?);
    }

    (cursor == bytes.len()).then_some(argv)
}

fn push(out: &mut Vec<u8>, bytes: &[u8]) {
    out.extend((bytes.len() as u32).to_le_bytes());
    out.extend(bytes);
}

fn take_u32(bytes: &[u8], cursor: &mut usize) -> Option<u32> {
    let end = cursor.checked_add(4)?;
    let value = u32::from_le_bytes(bytes.get(*cursor..end)?.try_into().ok()?);
    *cursor = end;
    Some(value)
}

fn take_os(bytes: &[u8], cursor: &mut usize) -> Option<OsString> {
    let length = take_u32(bytes, cursor)? as usize;
    let end = cursor.checked_add(length)?;
    let value = OsString::from_vec(bytes.get(*cursor..end)?.to_vec());
    *cursor = end;
    Some(value)
}

fn send_job(stream: &UnixStream, payload: &[u8], fds: [RawFd; 3]) -> io::Result<()> {
    let mut framed = Vec::with_capacity(payload.len() + 4);
    framed.extend((payload.len() as u32).to_le_bytes());
    framed.extend(payload);

    let mut control = [0u8; CONTROL_SPACE];
    let header = control.as_mut_ptr().cast::<CmsgHdr>();

    unsafe {
        (*header).len = CONTROL_LEN;
        (*header).level = SOL_SOCKET;
        (*header).kind = SCM_RIGHTS;
        let slots = control.as_mut_ptr().add(CMSG_HEADER).cast::<c_int>();
        for (slot, fd) in fds.iter().enumerate() {
            slots.add(slot).write(*fd);
        }
    }

    let iov = IoVec {
        base: framed.as_ptr().cast(),
        len: framed.len(),
    };
    let message = MsgHdr {
        name: ptr::null_mut(),
        namelen: 0,
        iov: &iov as *const IoVec as *mut IoVec,
        iovlen: 1,
        control: control.as_mut_ptr().cast(),
        controllen: CONTROL_SPACE,
        flags: 0,
    };

    let sent = unsafe { sendmsg(stream.as_raw_fd(), &message, 0) };

    if sent < 0 {
        return Err(io::Error::last_os_error());
    }
    if sent as usize != framed.len() {
        return Err(io::Error::other("the job was cut short"));
    }

    Ok(())
}

fn receive_job(stream: &mut UnixStream) -> io::Result<(Vec<u8>, Vec<OwnedFd>)> {
    let mut buffer = vec![0u8; JOB_LIMIT];
    let mut control = [0u8; CONTROL_SPACE];
    let iov = IoVec {
        base: buffer.as_mut_ptr().cast(),
        len: buffer.len(),
    };
    let mut message = MsgHdr {
        name: ptr::null_mut(),
        namelen: 0,
        iov: &iov as *const IoVec as *mut IoVec,
        iovlen: 1,
        control: control.as_mut_ptr().cast(),
        controllen: CONTROL_SPACE,
        flags: 0,
    };

    let read = unsafe { recvmsg(stream.as_raw_fd(), &mut message, MSG_CMSG_CLOEXEC) };

    if read <= 0 {
        return Err(io::Error::last_os_error());
    }

    let mut passed = Vec::new();
    let header = control.as_ptr().cast::<CmsgHdr>();

    if message.controllen >= CMSG_HEADER {
        unsafe {
            if (*header).level == SOL_SOCKET && (*header).kind == SCM_RIGHTS {
                let count = ((*header).len - CMSG_HEADER) / std::mem::size_of::<c_int>();
                let fds = control.as_ptr().add(CMSG_HEADER).cast::<c_int>();
                for slot in 0..count {
                    passed.push(OwnedFd::from_raw_fd(fds.add(slot).read()));
                }
            }
        }
    }

    let read = read as usize;

    if read < 4 {
        return Err(io::Error::other("the job carried no length"));
    }

    let length = u32::from_le_bytes(buffer[..4].try_into().unwrap_or_default()) as usize;
    let mut payload = buffer[4..read].to_vec();

    if payload.len() < length {
        let mut rest = vec![0u8; length - payload.len()];
        stream.read_exact(&mut rest)?;
        payload.extend(rest);
    }

    payload.truncate(length);

    Ok((payload, passed))
}

pub(crate) fn write_frame(stream: &mut UnixStream, payload: &[u8]) -> io::Result<()> {
    stream.write_all(&(payload.len() as u32).to_le_bytes())?;
    stream.write_all(payload)?;
    stream.flush()
}

pub(crate) fn read_frame(stream: &mut UnixStream) -> io::Result<Vec<u8>> {
    let mut header = [0u8; 4];
    stream.read_exact(&mut header)?;
    let length = u32::from_le_bytes(header) as usize;
    if length > JOB_LIMIT {
        return Err(io::Error::other("an oversized frame"));
    }
    let mut payload = vec![0u8; length];
    stream.read_exact(&mut payload)?;
    Ok(payload)
}

pub trait Starting {
    fn ended(&mut self) -> Option<String>;
}

impl Starting for std::process::Child {
    fn ended(&mut self) -> Option<String> {
        match self.try_wait() {
            Ok(Some(status)) => Some(format!(
                "the wine session gave up with {}",
                exit_code(status)
            )),
            _ => None,
        }
    }
}

pub fn submit<S>(socket: &Path, lock: &Path, argv: &[OsString], start: S) -> io::Result<i32>
where
    S: Fn() -> io::Result<Box<dyn Starting>>,
{
    let spare = File::open("/dev/null").ok();
    let fds = stdio(spare.as_ref().map_or(-1, |file| file.as_raw_fd()));
    let mut last = io::Error::other("no attempt was made");

    for _ in 0..ATTEMPTS {
        let mut stream = match connect_or_start(socket, lock, &start) {
            Ok(stream) => stream,
            Err(error) => {
                last = error;
                continue;
            }
        };

        send_job(&stream, &encode(argv), fds)?;

        let payload = read_frame(&mut stream)?;
        return if payload.len() == 4 {
            Ok(i32::from_le_bytes(
                payload[..4].try_into().unwrap_or_default(),
            ))
        } else {
            Err(io::Error::other("the wine session sent a malformed status"))
        };
    }

    Err(last)
}

pub fn join(socket: &Path, lock: &Path, argv: &[OsString]) -> io::Result<Option<i32>> {
    let file = match File::create(lock) {
        Ok(file) => file,
        Err(error) if error.kind() == io::ErrorKind::NotFound => return Ok(None),
        Err(error) => return Err(error),
    };
    let guard = Lock::hold(file.as_raw_fd())?;
    let mut stream = match UnixStream::connect(socket) {
        Ok(stream) => stream,
        Err(error)
            if matches!(
                error.kind(),
                io::ErrorKind::NotFound | io::ErrorKind::ConnectionRefused
            ) =>
        {
            return Ok(None)
        }
        Err(error) => return Err(error),
    };
    let spare = File::open("/dev/null").ok();
    let fds = stdio(spare.as_ref().map_or(-1, |file| file.as_raw_fd()));

    send_job(&stream, &encode(argv), fds)?;
    drop(guard);

    let status = match read_frame(&mut stream)? {
        payload if payload.len() == 4 => Some(i32::from_le_bytes(
            payload[..4].try_into().unwrap_or_default(),
        )),
        _ => return Err(io::Error::other("the wine session sent a malformed status")),
    };

    Ok(status)
}

fn stdio(fallback: RawFd) -> [RawFd; 3] {
    let mut fds = [fallback; 3];

    for (slot, fd) in fds.iter_mut().enumerate() {
        let given = slot as RawFd;
        if unsafe { fcntl(given, F_GETFD) } != -1 {
            *fd = given;
        }
    }

    fds
}

fn connect_or_start<S>(socket: &Path, lock: &Path, start: &S) -> io::Result<UnixStream>
where
    S: Fn() -> io::Result<Box<dyn Starting>>,
{
    let file = File::create(lock)?;
    let _guard = Lock::hold(file.as_raw_fd())?;

    if let Ok(stream) = UnixStream::connect(socket) {
        return Ok(stream);
    }

    let _ = std::fs::remove_file(socket);
    let mut starting = start()?;

    let deadline = Instant::now() + START_TIMEOUT;

    loop {
        if let Ok(stream) = UnixStream::connect(socket) {
            return Ok(stream);
        }
        if let Some(ended) = starting.ended() {
            return Err(io::Error::other(ended));
        }
        if Instant::now() >= deadline {
            return Err(io::Error::other("the wine session did not start"));
        }
        thread::sleep(TICK);
    }
}

pub(crate) struct Lock(RawFd);

impl Lock {
    pub(crate) fn hold(fd: RawFd) -> io::Result<Self> {
        if unsafe { flock(fd, LOCK_EX) } == -1 {
            return Err(io::Error::last_os_error());
        }

        Ok(Self(fd))
    }

    pub(crate) fn try_hold(fd: RawFd) -> Option<Self> {
        (unsafe { flock(fd, LOCK_EX | LOCK_NB) } != -1).then_some(Self(fd))
    }
}

impl Drop for Lock {
    fn drop(&mut self) {
        unsafe {
            flock(self.0, LOCK_UN);
        }
    }
}

pub fn run_broker(args: &[OsString]) -> i32 {
    let Some((socket, rest)) = args.split_first() else {
        note!("cabinet-wine: a wine session needs a socket");
        return 127;
    };
    let Some(runner) = rest.first() else {
        note!("cabinet-wine: a wine session needs a Wine runner");
        return 127;
    };
    let socket = PathBuf::from(socket);
    if let Some(directory) = socket.parent() {
        let _ = DIRECTORY.set(directory.to_path_buf());
    }
    let lock = socket.with_extension("lock");
    let record = socket.with_extension("session");
    let lock_file = match File::options()
        .create(true)
        .read(true)
        .write(true)
        .truncate(false)
        .open(&lock)
    {
        Ok(file) => file,
        Err(error) => {
            note!("cabinet-wine: cannot open {lock:?}: {error}");
            return 127;
        }
    };

    divert_diagnostics(&socket.with_extension("log"));

    if unsafe { prctl(PR_SET_CHILD_SUBREAPER, 1) } == -1 {
        note!(
            "cabinet-wine: cannot become a child subreaper: {}",
            io::Error::last_os_error()
        );
        return 127;
    }

    let listener = match UnixListener::bind(&socket) {
        Ok(listener) => listener,
        Err(error) => {
            note!("cabinet-wine: cannot serve {socket:?}: {error}");
            return 127;
        }
    };
    let socket_identity = file_identity(&socket);

    if listener.set_nonblocking(true).is_err() {
        note!("cabinet-wine: cannot poll {socket:?}");
        return 127;
    }

    let prefix = std::env::var_os("WINEPREFIX");
    let _record = remember_session(&record, prefix.as_deref(), runner);
    let record_identity = file_identity(&record);
    let watcher = x11::Watcher::start();
    let live = Arc::new(AtomicUsize::new(0));
    let activity = Arc::new(Mutex::new(Instant::now()));
    let owned = Arc::new(Mutex::new(Vec::new()));
    let variables = Arc::new(Mutex::new(HashSet::new()));

    loop {
        match listener.accept() {
            Ok((stream, _)) => admit(
                stream,
                runner,
                prefix.as_deref(),
                &live,
                &activity,
                &owned,
                &variables,
            ),
            Err(error) if error.kind() == io::ErrorKind::WouldBlock => {
                let exit_unclaimed = reap_orphans(&owned);

                let idle = activity
                    .lock()
                    .unwrap_or_else(PoisonError::into_inner)
                    .elapsed();

                if idle >= IDLE_GRACE {
                    match retire(
                        &lock_file,
                        (&socket, socket_identity),
                        (&record, record_identity),
                        &live,
                        &activity,
                        || listener.accept().map(|(stream, _)| stream),
                        end_descendants,
                    ) {
                        Retirement::Continue => {}
                        Retirement::Admit(stream) => admit(
                            stream,
                            runner,
                            prefix.as_deref(),
                            &live,
                            &activity,
                            &owned,
                            &variables,
                        ),
                        Retirement::Retired => break,
                    }
                }

                let wait = if exit_unclaimed {
                    TICK
                } else if live.load(Ordering::SeqCst) > 0 {
                    WATCH
                } else {
                    WATCH.min(IDLE_GRACE.saturating_sub(idle)).max(TICK)
                };
                wait_readable(&[listener.as_raw_fd()], Some(wait));
            }
            Err(error) => {
                note!("cabinet-wine: cannot accept on {socket:?}: {error}");
                break;
            }
        }
    }

    drop(watcher);
    reap_orphans(&owned);

    0
}

fn divert_diagnostics(log: &Path) {
    let Ok(file) = File::options().create(true).append(true).open(log) else {
        return;
    };

    unsafe {
        dup2(file.as_raw_fd(), 2);
    }
}

fn remember_session(record: &Path, prefix: Option<&OsStr>, runner: &OsStr) -> Option<File> {
    let mut written = Vec::new();

    if let Some(prefix) = prefix {
        written.extend_from_slice(b"prefix ");
        written.extend_from_slice(prefix.as_bytes());
        written.push(b'\n');
    }

    written.extend_from_slice(b"runner ");
    written.extend_from_slice(runner.as_bytes());
    written.push(b'\n');

    let mut file = File::create(record).ok()?;
    file.write_all(&written).ok()?;
    Some(file)
}

fn admit(
    stream: UnixStream,
    runner: &OsStr,
    prefix: Option<&OsStr>,
    live: &Arc<AtomicUsize>,
    activity: &Arc<Mutex<Instant>>,
    owned: &Arc<Mutex<Vec<i32>>>,
    variables: &Arc<Mutex<HashSet<String>>>,
) {
    live.fetch_add(1, Ordering::SeqCst);
    let runner = runner.to_os_string();
    let prefix = prefix.map(OsStr::to_os_string);
    let counted = Job::new(Arc::clone(live), Arc::clone(activity));
    let owned = Arc::clone(owned);
    let variables = Arc::clone(variables);
    thread::spawn(move || {
        serve(
            stream,
            &runner,
            prefix.as_deref(),
            &owned,
            &variables,
            counted,
        );
    });
}

fn end_descendants() {
    let session = unsafe { getpid() };
    shut_down_wineservers(session, Instant::now() + IDLE_GRACE);
    let deadline = Instant::now() + IDLE_GRACE;

    loop {
        let left = descendants(&process_snapshot(), session);
        if left.is_empty() || Instant::now() >= deadline {
            return;
        }

        for pid in left {
            unsafe {
                kill(pid, SIGKILL);
                waitpid(pid, ptr::null_mut(), WNOHANG);
            }
        }

        thread::sleep(TICK);
    }
}

fn shut_down_wineservers(session: i32, deadline: Instant) {
    loop {
        let left = wineservers(&process_snapshot(), session);
        if left.is_empty() || Instant::now() >= deadline {
            return;
        }

        for pid in left {
            unsafe {
                kill(pid, SIGINT);
                waitpid(pid, ptr::null_mut(), WNOHANG);
            }
        }

        thread::sleep(TICK);
    }
}

fn wineservers(processes: &[ProcessInfo], root: i32) -> Vec<i32> {
    let below = descendants(processes, root);

    processes
        .iter()
        .filter(|process| {
            below.contains(&process.pid) && process.comm == "wineserver" && process.state != b'Z'
        })
        .map(|process| process.pid)
        .collect()
}

fn descendants(processes: &[ProcessInfo], root: i32) -> Vec<i32> {
    let mut found = vec![root];
    let mut index = 0;

    while index < found.len() {
        let parent = found[index];
        found.extend(
            processes
                .iter()
                .filter(|process| process.parent == parent && process.pid != root)
                .map(|process| process.pid),
        );
        index += 1;
    }

    found.remove(0);
    found
}

struct Job {
    live: Arc<AtomicUsize>,
    activity: Arc<Mutex<Instant>>,
    admitted: bool,
}

impl Job {
    fn new(live: Arc<AtomicUsize>, activity: Arc<Mutex<Instant>>) -> Self {
        Self {
            live,
            activity,
            admitted: false,
        }
    }

    fn admit(&mut self) {
        self.admitted = true;
        *self.activity.lock().unwrap_or_else(PoisonError::into_inner) = Instant::now();
    }
}

impl Drop for Job {
    fn drop(&mut self) {
        if self.admitted {
            *self.activity.lock().unwrap_or_else(PoisonError::into_inner) = Instant::now();
        }
        self.live.fetch_sub(1, Ordering::SeqCst);
    }
}

enum Retirement {
    Continue,
    Admit(UnixStream),
    Retired,
}

fn retire<A, E>(
    lock: &File,
    socket: (&Path, Option<(u64, u64)>),
    record: (&Path, Option<(u64, u64)>),
    live: &AtomicUsize,
    activity: &Mutex<Instant>,
    accept: A,
    end: E,
) -> Retirement
where
    A: FnOnce() -> io::Result<UnixStream>,
    E: FnOnce(),
{
    let Ok(_guard) = Lock::hold(lock.as_raw_fd()) else {
        return Retirement::Continue;
    };

    if live.load(Ordering::SeqCst) > 0
        || activity
            .lock()
            .unwrap_or_else(PoisonError::into_inner)
            .elapsed()
            < IDLE_GRACE
    {
        return Retirement::Continue;
    }

    match accept() {
        Ok(stream) => return Retirement::Admit(stream),
        Err(error) if error.kind() == io::ErrorKind::WouldBlock => {}
        Err(error) => {
            note!("cabinet-wine: cannot make the final session check: {error}");
            return Retirement::Continue;
        }
    }

    remove_if_unchanged(socket.0, socket.1);
    end();
    remove_if_unchanged(record.0, record.1);

    Retirement::Retired
}

pub(crate) fn file_identity(path: &Path) -> Option<(u64, u64)> {
    std::fs::symlink_metadata(path)
        .ok()
        .map(|metadata| (metadata.dev(), metadata.ino()))
}

pub(crate) fn remove_if_unchanged(path: &Path, expected: Option<(u64, u64)>) {
    let Some(expected) = expected else {
        return;
    };

    if file_identity(path) == Some(expected) {
        let _ = std::fs::remove_file(path);
    }
}

fn serve(
    mut stream: UnixStream,
    runner: &OsStr,
    prefix: Option<&OsStr>,
    owned: &Mutex<Vec<i32>>,
    variables: &Mutex<HashSet<String>>,
    mut counted: Job,
) {
    let Ok((payload, passed)) = receive_job(&mut stream) else {
        return;
    };
    let Some(argv) = decode(&payload) else {
        let _ = write_frame(&mut stream, &127i32.to_le_bytes());
        return;
    };

    if passed.len() != 3 {
        let _ = write_frame(&mut stream, &127i32.to_le_bytes());
        return;
    }

    counted.admit();
    let mirror = passed.get(2).and_then(|fd| Spare::of(fd.as_raw_fd()));
    let log = prefix
        .filter(|_| hosts_plugin(&argv))
        .map(|prefix| Path::new(prefix).join(crate::WINE_LOG));
    let mut passed = passed;

    if let Some(log) = log.as_deref() {
        ROTATED.call_once(|| rotate(log));
        record(log, &format!("started {}", shown(&argv)));

        if let Some(stderr) = passed.pop() {
            passed.push(tee(stderr, log.to_path_buf(), plugin_name(&argv)));
        }
    }

    let started = start_owned(owned, runner, &argv, passed, prefix, variables);
    let ended = match started {
        Ok(mut child) => {
            drop(mirror);
            let group = child.id() as i32;
            let ended = supervise(&mut child, group, &argv, &mut stream);
            forget(owned, group);
            ended
        }
        Err(error) => {
            let reason = format!("cannot start Wine {runner:?}: {error}");
            note!("cabinet-wine: {reason}");

            if let Some(spare) = mirror.as_ref() {
                spare.tell(&format!("cabinet-wine: {reason}"));
            }

            if let Some(log) = log.as_deref() {
                record(log, &reason);
            }

            Ended::new(127, "Wine could not be started")
        }
    };

    if let Some(directory) = DIRECTORY.get() {
        crate::release_relocated(&argv, directory);
    }

    if let Some(log) = log.as_deref() {
        record(
            log,
            &format!("ended with status {}: {}", ended.status, ended.why),
        );
    }

    let _ = write_frame(&mut stream, &ended.status.to_le_bytes());
}

struct Ended {
    status: i32,
    why: &'static str,
}

impl Ended {
    fn new(status: i32, why: &'static str) -> Self {
        Self { status, why }
    }
}

static ROTATED: Once = Once::new();

static DIRECTORY: OnceLock<PathBuf> = OnceLock::new();

pub fn hosts_plugin(argv: &[OsString]) -> bool {
    argv.first()
        .and_then(|host| expected_process_name(host))
        .is_some_and(|name| name.starts_with(YABRIDGE_HOST))
}

fn shown(argv: &[OsString]) -> String {
    argv.iter()
        .map(|arg| arg.to_string_lossy())
        .collect::<Vec<_>>()
        .join(" ")
}

fn plugin_name(argv: &[OsString]) -> String {
    argv.get(2)
        .and_then(|plugin| Path::new(plugin).file_stem())
        .map_or_else(
            || "plugin host".to_string(),
            |name| name.to_string_lossy().into_owned(),
        )
}

fn tee(to: OwnedFd, log: PathBuf, source: String) -> OwnedFd {
    let to = File::from(to);

    if to.metadata().is_ok_and(|metadata| metadata.is_file()) {
        return OwnedFd::from(to);
    }

    let Ok((reader, writer)) = UnixStream::pair() else {
        return OwnedFd::from(to);
    };

    thread::spawn(move || copy(reader, to, &log, &source));
    OwnedFd::from(writer)
}

fn copy(mut from: impl Read, to: impl Write, log: &Path, source: &str) {
    let mut to = Some(to);
    let mut buffer = [0u8; 8192];
    let mut partial = Vec::new();

    loop {
        let read = match from.read(&mut buffer) {
            Ok(0) => break,
            Ok(read) => read,
            Err(error) if error.kind() == io::ErrorKind::Interrupted => continue,
            Err(_) => break,
        };

        if to
            .as_mut()
            .is_some_and(|out| out.write_all(&buffer[..read]).is_err())
        {
            to = None;
        }

        partial.extend_from_slice(&buffer[..read]);
        let complete = partial
            .iter()
            .rposition(|byte| *byte == b'\n')
            .map_or(0, |at| at + 1);
        if complete > 0 {
            let lines: Vec<u8> = partial.drain(..complete).collect();
            append(log, &tagged(source, &lines));
        }
    }

    if !partial.is_empty() {
        partial.push(b'\n');
        append(log, &tagged(source, &partial));
    }
}

fn tagged(source: &str, lines: &[u8]) -> Vec<u8> {
    let stamp = format!("{} [{source}] ", clock());
    let mut written = Vec::with_capacity(lines.len());

    for line in lines.split_inclusive(|byte| *byte == b'\n') {
        written.extend_from_slice(stamp.as_bytes());
        written.extend_from_slice(line);
    }

    written
}

fn record(log: &Path, what: &str) {
    append(log, &tagged("cabinet", format!("{what}\n").as_bytes()));
}

fn append(log: &Path, bytes: &[u8]) {
    let Ok(mut file) = File::options().create(true).append(true).open(log) else {
        return;
    };

    if file
        .metadata()
        .is_ok_and(|metadata| metadata.len() < WINE_LOG_LIMIT)
    {
        let _ = file.write_all(bytes);
    }
}

fn rotate(log: &Path) {
    let mut older = log.as_os_str().to_os_string();
    older.push(".1");
    let _ = std::fs::rename(log, older);
}

fn clock() -> String {
    let seconds = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map_or(0, |since| since.as_secs())
        % 86_400;

    format!(
        "{:02}:{:02}:{:02} UTC",
        seconds / 3600,
        seconds / 60 % 60,
        seconds % 60
    )
}

struct Spare(RawFd);

impl Spare {
    fn of(fd: RawFd) -> Option<Self> {
        let copy = unsafe { fcntl(fd, F_DUPFD_CLOEXEC, 0) };

        (copy != -1).then_some(Self(copy))
    }

    fn tell(&self, told: &str) {
        let mut file = unsafe { std::mem::ManuallyDrop::new(File::from_raw_fd(self.0)) };
        let _ = writeln!(file, "{told}");
    }
}

impl Drop for Spare {
    fn drop(&mut self) {
        unsafe {
            close(self.0);
        }
    }
}

fn start_owned(
    owned: &Mutex<Vec<i32>>,
    runner: &OsStr,
    argv: &[OsString],
    passed: Vec<OwnedFd>,
    prefix: Option<&OsStr>,
    variables: &Mutex<HashSet<String>>,
) -> io::Result<std::process::Child> {
    let mut held = owned.lock().unwrap_or_else(PoisonError::into_inner);
    let child = spawn(runner, argv, passed, prefix, variables)?;
    held.push(child.id() as i32);

    Ok(child)
}

fn spawn(
    runner: &OsStr,
    argv: &[OsString],
    passed: Vec<OwnedFd>,
    prefix: Option<&OsStr>,
    variables: &Mutex<HashSet<String>>,
) -> io::Result<std::process::Child> {
    let mut command = Command::new(runner);
    command.args(argv);
    command.env_remove("WINELOADER");
    let environment = prefix_environment(prefix, |path| std::fs::read_to_string(path).ok());
    let mut controlled = variables.lock().unwrap_or_else(PoisonError::into_inner);
    controlled.extend(environment.iter().map(|(key, _)| key.clone()));
    for key in controlled.iter() {
        command.env_remove(key);
    }
    drop(controlled);

    for (key, value) in environment {
        match value {
            Some(value) => command.env(key, value),
            None => command.env_remove(key),
        };
    }

    if passed.len() == 3 {
        let mut passed = passed.into_iter();
        command.stdin(Stdio::from(passed.next().unwrap()));
        command.stdout(Stdio::from(passed.next().unwrap()));
        command.stderr(Stdio::from(passed.next().unwrap()));
    }

    let session = unsafe { getpid() };

    unsafe {
        command.pre_exec(move || {
            if prctl(PR_SET_PDEATHSIG, SIGKILL) == -1 {
                return Err(io::Error::last_os_error());
            }
            if getppid() != session {
                return Err(io::Error::other(
                    "the wine session went away while starting",
                ));
            }
            if setpgid(0, 0) == -1 {
                return Err(io::Error::last_os_error());
            }

            Ok(())
        });
    }

    command.spawn()
}

fn prefix_environment<R>(prefix: Option<&OsStr>, read: R) -> Vec<(String, Option<String>)>
where
    R: Fn(&Path) -> Option<String>,
{
    let Some(recorded) = prefix.and_then(|p| read(&Path::new(p).join(crate::ENV_MARKER))) else {
        return Vec::new();
    };

    recorded
        .lines()
        .filter_map(|line| {
            let line = line.trim();
            if line.starts_with('#') {
                return None;
            }
            let (key, value) = line.split_once('=')?;
            let key = key.trim_end();
            if key.is_empty() || crate::CABINET_OWNED.contains(&key) {
                return None;
            }
            Some((
                key.to_string(),
                (!value.is_empty()).then(|| value.to_string()),
            ))
        })
        .collect()
}

fn supervise(
    child: &mut std::process::Child,
    group: i32,
    argv: &[OsString],
    stream: &mut UnixStream,
) -> Ended {
    let expected = argv.first().and_then(|host| expected_process_name(host));
    let yabridge_host = expected
        .as_deref()
        .is_some_and(|name| name.starts_with(YABRIDGE_HOST));
    let identity = yabridge_host.then(|| argv.get(3)).flatten();
    let mut seen: Option<(ProcessInfo, Option<PidFd>)> = None;
    let mut named = false;
    let mut launcher = None;
    let mut launcher_ended = None;
    let launcher_exit = PidFd::of_child(child.id() as i32);
    let collecting = if yabridge_host {
        Duration::ZERO
    } else {
        LAUNCHER_GRACE
    };
    let mut search = TICK;

    loop {
        if launcher.is_none() {
            match child.try_wait() {
                Ok(Some(status)) => {
                    launcher = Some(exit_code(status));
                    launcher_ended = Some(Instant::now());

                    if expected.is_none() {
                        terminate_tree(group);
                        return Ended::new(launcher.unwrap_or(127), "Wine exited");
                    }
                }
                Ok(None) => {}
                Err(error) => {
                    note!("cabinet-wine: cannot check Wine: {error}");
                    terminate_tree(group);
                    let _ = child.wait();
                    return Ended::new(127, "Cabinet could not watch Wine");
                }
            }
        }

        if hung_up(stream) {
            terminate_tree(group);
            let _ = child.wait();
            return Ended::new(128 + SIGTERM, "the DAW let go of the plugin");
        }

        if let Some(expected) = expected.as_deref() {
            if let Some(observed) = seen.as_ref() {
                let current: Vec<ProcessInfo> = process_info(observed.0.pid).into_iter().collect();
                named = named || current.iter().any(|process| process.comm == expected);

                if !alive(observed, &current, yabridge_host) {
                    if named || launcher_ended.is_some_and(|ended| ended.elapsed() >= HOST_GRACE) {
                        let status = finish(child, group, launcher, collecting);
                        return Ended::new(status, "the plugin host ended");
                    }

                    seen = None;
                }
            } else if let Some(found) = find_host(
                &process_snapshot(),
                group,
                unsafe { getpid() },
                expected,
                identity.map(OsString::as_os_str),
                |pid| std::fs::read(format!("/proc/{pid}/cmdline")).ok(),
            ) {
                if found.state == b'Z' && found.comm == expected {
                    let status = finish(child, group, launcher, collecting);
                    return Ended::new(status, "the plugin host's main thread had died");
                }

                named = found.comm == expected;
                seen = Some((found.clone(), PidFd::open(&found)));
            } else if launcher_ended.is_some_and(|ended| ended.elapsed() >= HOST_GRACE) {
                terminate_tree(group);
                return Ended::new(launcher.unwrap_or(127), "the plugin host never appeared");
            }
        }

        let mut watched = vec![stream.as_raw_fd()];
        watched.extend(
            launcher
                .is_none()
                .then_some(launcher_exit.as_ref())
                .flatten()
                .map(|pidfd| pidfd.0),
        );
        watched.extend(
            seen.as_ref()
                .and_then(|(_, pidfd)| pidfd.as_ref())
                .map(|pidfd| pidfd.0),
        );

        let wait = if launcher.is_none() && launcher_exit.is_none() {
            Some(TICK)
        } else if expected.is_none() {
            None
        } else if let Some((_, pidfd)) = seen.as_ref() {
            (yabridge_host || pidfd.is_none()).then_some(WATCH)
        } else {
            let wait = search;
            search = (search * 2).min(WATCH);
            Some(wait)
        };

        wait_readable(&watched, wait);
    }
}

fn finish(
    child: &mut std::process::Child,
    group: i32,
    launcher: Option<i32>,
    collecting: Duration,
) -> i32 {
    let reported = launcher.or_else(|| exited_within(child, collecting));
    terminate_tree(group);

    reported.unwrap_or_else(|| child.wait().map(exit_code).unwrap_or(127))
}

fn exited_within(child: &mut std::process::Child, grace: Duration) -> Option<i32> {
    let deadline = Instant::now() + grace;

    loop {
        match child.try_wait() {
            Ok(Some(status)) => return Some(exit_code(status)),
            Ok(None) if Instant::now() < deadline => thread::sleep(TICK),
            _ => return None,
        }
    }
}

fn alive(
    observed: &(ProcessInfo, Option<PidFd>),
    processes: &[ProcessInfo],
    yabridge_host: bool,
) -> bool {
    let (host, pidfd) = observed;
    let current = processes
        .iter()
        .find(|process| process.pid == host.pid && process.start_time == host.start_time);

    if yabridge_host && current.is_some_and(|process| process.state == b'Z') {
        return false;
    }

    match pidfd {
        Some(pidfd) => !pidfd.signalled(),
        None => current.is_some_and(|process| process.state != b'Z'),
    }
}

pub(crate) fn wait_readable(fds: &[RawFd], timeout: Option<Duration>) {
    let mut polled: Vec<PollFd> = fds
        .iter()
        .map(|&fd| PollFd {
            fd,
            events: POLLIN,
            revents: 0,
        })
        .collect();
    let timeout = timeout.map_or(-1, |timeout| timeout.as_millis() as c_int);

    unsafe {
        poll(polled.as_mut_ptr(), polled.len(), timeout);
    }
}

fn hung_up(stream: &UnixStream) -> bool {
    readable(stream.as_raw_fd())
}

pub(crate) fn readable(fd: RawFd) -> bool {
    let mut pollfd = PollFd {
        fd,
        events: POLLIN,
        revents: 0,
    };
    let result = unsafe { poll(&mut pollfd, 1, 0) };

    result > 0 && pollfd.revents & (POLLIN | POLLERR | POLLHUP) != 0
}

fn forget(owned: &Mutex<Vec<i32>>, pid: i32) {
    if let Ok(mut owned) = owned.lock() {
        owned.retain(|held| *held != pid);
    }
}

fn reap_orphans(owned: &Mutex<Vec<i32>>) -> bool {
    loop {
        let mut exited = ChildInfo::default();

        if unsafe { waitid(P_ALL, 0, &mut exited, WEXITED | WNOHANG | WNOWAIT) } != 0
            || exited.pid == 0
        {
            return false;
        }

        let Ok(owned) = owned.lock() else {
            return false;
        };

        if owned.contains(&exited.pid) {
            return true;
        }

        unsafe {
            waitpid(exited.pid, ptr::null_mut(), WNOHANG);
        }
    }
}

pub fn exit_code(status: std::process::ExitStatus) -> i32 {
    status
        .code()
        .unwrap_or_else(|| 128 + status.signal().unwrap_or(1))
}

pub fn expected_process_name(host: &OsStr) -> Option<String> {
    let mut name = Path::new(host).file_name()?.to_string_lossy().into_owned();

    if name.starts_with('-') {
        return None;
    }

    if name.ends_with(".so") {
        name.truncate(name.len() - 3);
    }
    if !name.to_ascii_lowercase().ends_with(".exe") {
        name.push_str(".exe");
    }

    name.truncate(name.len().min(15));

    Some(name)
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct ProcessInfo {
    pub pid: i32,
    pub parent: i32,
    pub group: i32,
    pub state: u8,
    pub threads: u32,
    pub start_time: u64,
    pub comm: String,
}

pub fn parse_process_stat(stat: &str) -> Option<ProcessInfo> {
    let open = stat.find('(')?;
    let close = stat.rfind(')')?;
    let pid = stat[..open].trim().parse().ok()?;
    let fields: Vec<&str> = stat[close + 1..].split_whitespace().collect();
    let state = fields.first()?.as_bytes().first().copied()?;
    let parent = fields.get(1)?.parse().ok()?;
    let group = fields.get(2)?.parse().ok()?;
    let threads = fields.get(17)?.parse().ok()?;
    let start_time = fields.get(19)?.parse().ok()?;

    Some(ProcessInfo {
        pid,
        parent,
        group,
        state,
        threads,
        start_time,
        comm: stat[open + 1..close].to_string(),
    })
}

fn process_snapshot() -> Vec<ProcessInfo> {
    let Ok(entries) = std::fs::read_dir("/proc") else {
        return Vec::new();
    };

    entries
        .filter_map(Result::ok)
        .filter_map(|entry| entry.file_name().to_str()?.parse::<i32>().ok())
        .filter_map(process_info)
        .collect()
}

fn process_info(pid: i32) -> Option<ProcessInfo> {
    parse_process_stat(&std::fs::read_to_string(format!("/proc/{pid}/stat")).ok()?)
}

fn find_host<R>(
    processes: &[ProcessInfo],
    group: i32,
    session: i32,
    expected: &str,
    identity: Option<&OsStr>,
    read_cmdline: R,
) -> Option<ProcessInfo>
where
    R: Fn(i32) -> Option<Vec<u8>>,
{
    processes
        .iter()
        .find(|process| process.group == group && process.comm == expected)
        .or_else(|| {
            let identity = identity?;
            processes.iter().find(|process| {
                process.pid != group
                    && process.comm != "start.exe"
                    && (process.group == group || process.parent == session)
                    && read_cmdline(process.pid).is_some_and(|cmdline| {
                        cmdline
                            .split(|byte| *byte == 0)
                            .any(|argument| argument == identity.as_bytes())
                    })
            })
        })
        .cloned()
}

fn terminate_tree(group: i32) {
    unsafe {
        kill(-group, SIGTERM);
    }

    for _ in 0..10 {
        if !has_live(group) {
            return;
        }
        thread::sleep(TICK);
    }

    unsafe {
        kill(-group, SIGKILL);
    }

    for _ in 0..20 {
        if !has_live(group) {
            return;
        }
        thread::sleep(TICK);
    }
}

fn has_live(group: i32) -> bool {
    process_snapshot()
        .iter()
        .any(|process| process.group == group && (process.state != b'Z' || process.threads > 1))
}

struct PidFd(RawFd);

impl PidFd {
    fn of_child(pid: i32) -> Option<Self> {
        let fd = unsafe { syscall(SYS_PIDFD_OPEN, pid as c_long, 0) };

        (fd >= 0).then_some(Self(fd as RawFd))
    }

    fn open(expected: &ProcessInfo) -> Option<Self> {
        let fd = unsafe { syscall(SYS_PIDFD_OPEN, expected.pid as c_long, 0) };
        let pidfd = (fd >= 0).then_some(Self(fd as RawFd))?;
        let current = process_info(expected.pid)?;

        (current.start_time == expected.start_time && current.comm == expected.comm)
            .then_some(pidfd)
    }

    fn signalled(&self) -> bool {
        let mut pollfd = PollFd {
            fd: self.0,
            events: POLLIN,
            revents: 0,
        };
        let result = unsafe { poll(&mut pollfd, 1, 0) };

        result > 0 && pollfd.revents & (POLLIN | POLLERR | POLLHUP) != 0
    }
}

impl Drop for PidFd {
    fn drop(&mut self) {
        unsafe {
            close(self.0);
        }
    }
}

const PR_SET_PDEATHSIG: i32 = 1;
const PR_SET_CHILD_SUBREAPER: i32 = 36;
const SIGINT: i32 = 2;
const SIGKILL: i32 = 9;
const SIGTERM: i32 = 15;
const WNOHANG: i32 = 1;
const WEXITED: i32 = 4;
const WNOWAIT: i32 = 0x0100_0000;
const P_ALL: c_int = 0;
const POLLIN: i16 = 1;
const POLLERR: i16 = 8;
const POLLHUP: i16 = 16;
const SYS_PIDFD_OPEN: c_long = 434;
const LOCK_EX: c_int = 2;
const F_SETLK: c_int = 6;
const F_RDLCK: c_short = 0;
const F_UNLCK: c_short = 2;
const SEEK_SET: c_short = 0;

#[repr(C)]
struct FileLock {
    kind: c_short,
    whence: c_short,
    start: i64,
    len: i64,
    pid: i32,
}
const LOCK_UN: c_int = 8;
const LOCK_NB: c_int = 4;
const SOL_SOCKET: c_int = 1;
const SCM_RIGHTS: c_int = 1;
const MSG_CMSG_CLOEXEC: c_int = 0x4000_0000;
const F_GETFD: c_int = 1;
const F_DUPFD_CLOEXEC: c_int = 1030;
const CMSG_HEADER: usize = 16;
const CONTROL_LEN: usize = CMSG_HEADER + 3 * 4;
const CONTROL_SPACE: usize = CMSG_HEADER + 16;
const JOB_LIMIT: usize = 64 * 1024;

#[repr(C)]
struct IoVec {
    base: *const u8,
    len: usize,
}

#[repr(C)]
struct MsgHdr {
    name: *mut c_void,
    namelen: u32,
    iov: *mut IoVec,
    iovlen: usize,
    control: *mut c_void,
    controllen: usize,
    flags: c_int,
}

#[repr(C)]
struct CmsgHdr {
    len: usize,
    level: c_int,
    kind: c_int,
}

#[repr(C)]
#[derive(Default)]
struct ChildInfo {
    _head: [c_int; 4],
    pid: i32,
    _rest: [c_int; 27],
}

#[repr(C)]
struct PollFd {
    fd: c_int,
    events: i16,
    revents: i16,
}

extern "C" {
    fn close(fd: c_int) -> c_int;
    fn dup2(old: c_int, new: c_int) -> c_int;
    fn flock(fd: c_int, operation: c_int) -> c_int;
    fn getpid() -> i32;
    fn getppid() -> i32;
    fn kill(pid: i32, signal: i32) -> i32;
    fn poll(fds: *mut PollFd, count: usize, timeout: c_int) -> c_int;
    fn fcntl(fd: c_int, command: c_int, ...) -> c_int;
    fn prctl(option: i32, ...) -> i32;
    fn recvmsg(fd: c_int, message: *mut MsgHdr, flags: c_int) -> isize;
    fn sendmsg(fd: c_int, message: *const MsgHdr, flags: c_int) -> isize;
    fn setpgid(pid: i32, pgid: i32) -> i32;
    fn syscall(number: c_long, ...) -> c_long;
    fn waitid(kind: c_int, id: u32, info: *mut ChildInfo, options: i32) -> c_int;
    fn waitpid(pid: i32, status: *mut i32, options: i32) -> i32;
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_held_lock_is_refused_rather_than_waited_for() {
        let path = std::env::temp_dir().join(format!("cabinet-try-lock-{}", std::process::id()));
        let first = File::create(&path).unwrap();
        let second = File::create(&path).unwrap();

        let held = Lock::try_hold(first.as_raw_fd());

        assert!(held.is_some());
        assert!(Lock::try_hold(second.as_raw_fd()).is_none());
        drop(held);
        assert!(Lock::try_hold(second.as_raw_fd()).is_some());
        std::fs::remove_file(path).unwrap();
    }

    fn process(pid: i32, parent: i32, state: u8, comm: &str, start_time: u64) -> ProcessInfo {
        ProcessInfo {
            pid,
            parent,
            group: parent,
            state,
            threads: 1,
            start_time,
            comm: comm.to_string(),
        }
    }

    fn grouped(pid: i32, parent: i32, group: i32, state: u8, comm: &str) -> ProcessInfo {
        ProcessInfo {
            pid,
            parent,
            group,
            state,
            threads: 1,
            start_time: pid as u64,
            comm: comm.to_string(),
        }
    }

    #[test]
    fn host_process_names_match_wines_truncated_executable_name() {
        assert_eq!(
            expected_process_name(OsStr::new("/app/yabridge-host.exe.so")),
            Some("yabridge-host.e".to_string())
        );
        assert_eq!(
            expected_process_name(OsStr::new("/app/yabridge-host-32.exe.so")),
            Some("yabridge-host-3".to_string())
        );
        assert_eq!(
            expected_process_name(OsStr::new("cmd")),
            Some("cmd.exe".to_string())
        );
        assert_eq!(expected_process_name(OsStr::new("--version")), None);
    }

    #[test]
    fn process_stat_parsing_handles_parentheses_in_the_command_name() {
        let mut fields = vec!["S".to_string(), "100".to_string(), "100".to_string()];
        fields.extend((0..16).map(|_| "0".to_string()));
        fields[17] = "3".to_string();
        fields.push("42".to_string());
        let stat = format!("123 (name ) with paren) {}", fields.join(" "));

        assert_eq!(
            parse_process_stat(&stat),
            Some(ProcessInfo {
                threads: 3,
                ..process(123, 100, b'S', "name ) with paren", 42)
            })
        );
    }

    #[test]
    fn a_job_owns_the_host_in_its_own_process_group() {
        let processes = vec![
            grouped(11, 9, 11, b'S', "start.exe"),
            grouped(12, 9, 11, b'S', "yabridge-host.e"),
            grouped(13, 9, 20, b'S', "yabridge-host.e"),
            grouped(14, 9, 11, b'S', "wineserver"),
        ];

        assert_eq!(
            find_host(&processes, 11, 9, "yabridge-host.e", None, |_| None)
                .unwrap()
                .pid,
            12
        );
        assert_eq!(
            find_host(&processes, 20, 9, "yabridge-host.e", None, |_| None)
                .unwrap()
                .pid,
            13
        );
        assert_eq!(
            find_host(&processes, 30, 9, "yabridge-host.e", None, |_| None),
            None
        );
    }

    #[test]
    fn a_job_prefers_its_named_host_over_processes_with_the_same_connection() {
        let processes = vec![
            grouped(11, 9, 11, b'S', "start.exe"),
            grouped(12, 9, 11, b'S', "wine"),
            grouped(13, 9, 11, b'S', "yabridge-host.e"),
        ];
        let identity = OsStr::new("/run/yabridge/yabridge-Waves-test");

        assert_eq!(
            find_host(&processes, 11, 9, "yabridge-host.e", Some(identity), |_| {
                Some([identity.as_bytes(), b"\0"].concat())
            })
            .unwrap()
            .pid,
            13
        );
    }

    #[test]
    fn a_launcher_carrying_the_connection_is_not_a_host() {
        let processes = vec![grouped(11, 9, 11, b'S', "start.exe")];
        let identity = OsStr::new("/run/yabridge/yabridge-Waves-test");

        assert_eq!(
            find_host(&processes, 11, 9, "yabridge-host.e", Some(identity), |_| {
                Some([identity.as_bytes(), b"\0"].concat())
            }),
            None
        );
    }

    #[test]
    fn a_wine_launcher_carrying_the_connection_is_not_a_host() {
        let processes = vec![grouped(11, 9, 11, b'S', "wine")];
        let identity = OsStr::new("/run/yabridge/yabridge-Waves-test");

        assert_eq!(
            find_host(&processes, 11, 9, "yabridge-host.e", Some(identity), |_| {
                Some([identity.as_bytes(), b"\0"].concat())
            }),
            None
        );
    }

    #[test]
    fn a_named_host_can_lead_its_process_group() {
        let processes = vec![grouped(11, 9, 11, b'S', "yabridge-host.e")];

        assert_eq!(
            find_host(&processes, 11, 9, "yabridge-host.e", None, |_| None)
                .unwrap()
                .pid,
            11
        );
    }

    #[test]
    fn a_reparented_host_sharing_a_launchers_connection_is_selected() {
        let processes = vec![
            grouped(11, 9, 11, b'S', "start.exe"),
            grouped(12, 9, 40, b'S', "wine"),
        ];
        let identity = OsStr::new("/run/yabridge/yabridge-Waves-test");

        assert_eq!(
            find_host(&processes, 11, 9, "yabridge-host.e", Some(identity), |_| {
                Some([identity.as_bytes(), b"\0"].concat())
            })
            .unwrap()
            .pid,
            12
        );
    }

    #[test]
    fn a_zombie_host_is_selected_without_a_command_line() {
        let processes = vec![
            grouped(11, 9, 11, b'S', "start.exe"),
            grouped(12, 9, 11, b'Z', "yabridge-host.e"),
        ];
        let identity = OsStr::new("/run/yabridge/yabridge-Waves-test");

        assert_eq!(
            find_host(&processes, 11, 9, "yabridge-host.e", Some(identity), |_| {
                None
            })
            .unwrap()
            .pid,
            12
        );
    }

    #[test]
    fn a_reparented_wine_process_is_owned_by_its_yabridge_connection() {
        let processes = vec![
            grouped(11, 9, 40, b'S', "wine"),
            grouped(12, 9, 40, b'S', "wine"),
            grouped(13, 8, 50, b'S', "wine"),
        ];
        let identity = OsStr::new("/run/user/1000/yabridge/c/yabridge-Sitala-unique");
        let cmdline = |pid| {
            let connection = match pid {
                11 | 13 => identity.as_bytes(),
                _ => b"/run/user/1000/yabridge/c/yabridge-Sitala-other",
            };
            Some([b"wine\0".as_slice(), b"host.exe\0", connection, b"\0"].concat())
        };

        assert_eq!(
            find_host(
                &processes,
                40,
                9,
                "yabridge-host.e",
                Some(identity),
                cmdline
            )
            .unwrap()
            .pid,
            11
        );
    }

    #[test]
    fn a_job_carries_the_calling_plugins_own_stdio() {
        let (client, mut server) = UnixStream::pair().unwrap();
        let argv: Vec<OsString> = ["host.exe.so", "vst3"].iter().map(OsString::from).collect();
        let file = std::fs::File::open("/dev/null").unwrap();
        let spare = file.as_raw_fd();

        send_job(&client, &encode(&argv), [spare, spare, spare]).unwrap();

        let (payload, passed) = receive_job(&mut server).unwrap();

        assert_eq!(decode(&payload), Some(argv));
        assert_eq!(passed.len(), 3);
        assert!(passed
            .iter()
            .all(|fd| fd.as_raw_fd() >= 0 && fd.as_raw_fd() != spare));

        drop(file);
    }

    #[test]
    fn a_session_of_one_prefix_never_collides_with_another() {
        let mut seen = Vec::new();

        for prefix in [
            "/p/klevgrand",
            "/p/helix-native",
            "/p/fabfilter",
            "/p/serum",
        ] {
            let name = key(OsStr::new(prefix));
            assert!(!seen.contains(&name), "{prefix} collided");
            seen.push(name);
        }
    }

    #[test]
    fn a_wine_job_sees_the_prefix_environment_as_it_is_when_the_job_starts() {
        let prefix = std::env::temp_dir().join(format!("cabinet-env-{}", std::process::id()));
        std::fs::create_dir_all(&prefix).unwrap();
        let marker = prefix.join(crate::ENV_MARKER);
        let seen = prefix.join("seen");
        let argv: Vec<OsString> = vec![
            "-c".into(),
            "printf %s \"$CABINET_PROBE\" > \"$0\"".into(),
            seen.clone().into(),
        ];

        for value in ["one", "two"] {
            std::fs::write(&marker, format!("CABINET_PROBE={value}\n")).unwrap();
            let mut child = spawn(
                OsStr::new("/bin/sh"),
                &argv,
                Vec::new(),
                Some(prefix.as_os_str()),
                &Mutex::new(HashSet::new()),
            )
            .unwrap();
            assert!(child.wait().unwrap().success());
            assert_eq!(std::fs::read_to_string(&seen).unwrap(), value);
        }

        std::fs::remove_dir_all(&prefix).unwrap();
    }

    #[test]
    fn a_job_is_owned_before_the_session_can_reap_it() {
        let owned = Arc::new(Mutex::new(Vec::new()));
        let script = format!("sleep 1; exit 3 # owned-{}", std::process::id());
        let argv: Vec<OsString> = vec!["-c".into(), script.clone().into()];
        let reaping = owned.lock().unwrap();
        let starting = {
            let owned = Arc::clone(&owned);
            thread::spawn(move || {
                let variables = Mutex::new(HashSet::new());
                let mut child = start_owned(
                    &owned,
                    OsStr::new("/bin/sh"),
                    &argv,
                    Vec::new(),
                    None,
                    &variables,
                )
                .unwrap();
                (
                    child.id() as i32,
                    child.wait().map(exit_code).unwrap_or(127),
                )
            })
        };

        thread::sleep(Duration::from_millis(200));
        let started_while_reaping = children_running(&script);
        drop(reaping);
        let (pid, status) = starting.join().unwrap();

        assert!(!started_while_reaping);
        assert_eq!(*owned.lock().unwrap(), [pid]);
        assert_eq!(status, 3);
    }

    fn children_running(script: &str) -> bool {
        let me = unsafe { getpid() };

        process_snapshot()
            .iter()
            .filter(|process| process.parent == me)
            .filter_map(|process| std::fs::read(format!("/proc/{}/cmdline", process.pid)).ok())
            .any(|cmdline| String::from_utf8_lossy(&cmdline).contains(script))
    }

    #[test]
    fn a_prefix_environment_skips_invalid_and_cabinet_owned_variables() {
        assert_eq!(
            prefix_environment(Some(OsStr::new("/prefix")), |path: &Path| {
                (path.file_name() == Some(OsStr::new(crate::ENV_MARKER))).then(|| {
                    "\n# a note\nnonsense\n=orphan\nKEEP=1\nGONE=\nWINEPREFIX=/elsewhere\n"
                        .to_string()
                })
            }),
            vec![
                ("KEEP".to_string(), Some("1".to_string())),
                ("GONE".to_string(), None),
            ]
        );
    }

    #[test]
    fn a_probe_does_not_restart_the_idle_period() {
        let live = Arc::new(AtomicUsize::new(1));
        let activity = Arc::new(Mutex::new(Instant::now() - IDLE_GRACE));
        let before = *activity.lock().unwrap();

        drop(Job::new(live, Arc::clone(&activity)));

        assert_eq!(*activity.lock().unwrap(), before);
    }

    #[test]
    fn a_dispatched_job_is_not_submitted_again_when_its_status_is_lost() {
        let directory = std::env::temp_dir().join(format!(
            "cabinet-no-replay-{}-{:?}",
            std::process::id(),
            thread::current().id()
        ));
        std::fs::create_dir_all(&directory).unwrap();
        let socket = directory.join("session.sock");
        let lock = directory.join("session.lock");
        let listener = UnixListener::bind(&socket).unwrap();
        let serving = thread::spawn(move || {
            let (mut first, _) = listener.accept().unwrap();
            let _ = receive_job(&mut first).unwrap();
            drop(first);
            thread::sleep(Duration::from_millis(100));
            listener.set_nonblocking(true).unwrap();
            listener.accept().is_ok()
        });

        let result = submit(&socket, &lock, &[OsString::from("one")], || {
            Err(io::Error::other("must not start"))
        });

        assert!(result.is_err());
        assert!(!serving.join().unwrap());
        std::fs::remove_dir_all(directory).unwrap();
    }

    #[test]
    fn a_joined_job_that_is_still_running_lets_another_job_join() {
        let directory = std::env::temp_dir().join(format!(
            "cabinet-join-{}-{:?}",
            std::process::id(),
            thread::current().id()
        ));
        std::fs::create_dir_all(&directory).unwrap();
        let socket = directory.join("session.sock");
        let lock = directory.join("session.lock");
        let listener = UnixListener::bind(&socket).unwrap();
        let serving = thread::spawn(move || {
            let (mut running, _) = listener.accept().unwrap();
            let _ = receive_job(&mut running).unwrap();
            let (mut stopping, _) = listener.accept().unwrap();
            let _ = receive_job(&mut stopping).unwrap();
            write_frame(&mut stopping, &7i32.to_le_bytes()).unwrap();
            write_frame(&mut running, &0i32.to_le_bytes()).unwrap();
        });
        let (sent, received) = std::sync::mpsc::channel();
        let running = {
            let (socket, lock) = (socket.clone(), lock.clone());
            thread::spawn(move || join(&socket, &lock, &[OsString::from("app")]).unwrap())
        };
        thread::sleep(Duration::from_millis(100));
        let stopping = thread::spawn(move || {
            sent.send(join(&socket, &lock, &[OsString::from("taskkill")]).unwrap())
                .unwrap();
        });

        assert_eq!(
            received.recv_timeout(Duration::from_secs(5)).unwrap(),
            Some(7)
        );
        stopping.join().unwrap();
        assert_eq!(running.join().unwrap(), Some(0));
        serving.join().unwrap();
        std::fs::remove_dir_all(directory).unwrap();
    }

    fn outliving(comm: &str) -> ((ProcessInfo, Option<PidFd>), ProcessInfo) {
        let me = process_info(unsafe { getpid() }).unwrap();
        let pidfd = PidFd(unsafe { syscall(SYS_PIDFD_OPEN, me.pid as c_long, 0) } as RawFd);
        let host = ProcessInfo {
            comm: comm.to_string(),
            ..me
        };
        let dead_leader = ProcessInfo {
            state: b'Z',
            ..host.clone()
        };

        ((host, Some(pidfd)), dead_leader)
    }

    #[test]
    fn a_yabridge_host_whose_main_thread_died_is_dead_though_its_other_threads_run() {
        let (observed, dead_leader) = outliving("yabridge-host.e");

        assert!(alive(&observed, std::slice::from_ref(&observed.0), true));
        assert!(!alive(&observed, &[dead_leader], true));
    }

    #[test]
    fn a_reparented_yabridge_host_whose_main_thread_died_is_dead() {
        let (observed, dead_leader) = outliving("wine");

        assert!(!alive(&observed, &[dead_leader], true));
    }

    #[test]
    fn any_other_program_may_outlive_its_main_thread() {
        let (observed, dead_leader) = outliving("cmd.exe");

        assert!(alive(&observed, &[dead_leader], false));
    }

    #[test]
    fn a_retiring_session_ends_only_what_it_started() {
        let process = |pid, parent| ProcessInfo {
            pid,
            parent,
            group: pid,
            state: b'S',
            threads: 1,
            start_time: 0,
            comm: String::new(),
        };
        let processes = [
            process(1, 0),
            process(10, 1),
            process(20, 10),
            process(21, 20),
            process(22, 10),
            process(30, 1),
            process(31, 30),
        ];

        let mut ended = descendants(&processes, 10);
        ended.sort();

        assert_eq!(ended, [20, 21, 22]);
    }

    #[test]
    fn a_retiring_session_shuts_down_only_its_own_live_wineservers() {
        let processes = [
            process(10, 1, b'S', "cabinet-wine", 0),
            process(20, 10, b'S', "wineserver", 0),
            process(21, 10, b'S', "services.exe", 0),
            process(22, 10, b'Z', "wineserver", 0),
            process(30, 1, b'S', "wineserver", 0),
        ];

        assert_eq!(wineservers(&processes, 10), [20]);
    }

    #[test]
    fn a_job_ends_its_hosts_surviving_threads_even_when_the_launcher_shares_its_connection() {
        use std::io::BufRead;

        let host = "import ctypes, os, signal, threading, time\n\
                    signal.signal(signal.SIGTERM, signal.SIG_IGN)\n\
                    threading.Thread(target=time.sleep, args=(30,)).start()\n\
                    libc = ctypes.CDLL(None)\n\
                    libc.prctl(15, b'yabridge-host.e', 0, 0, 0)\n\
                    print(os.getpid(), flush=True)\n\
                    time.sleep(1)\n\
                    libc.pthread_exit(None)\n";
        let script = format!(
            "import ctypes, subprocess, sys\n\
             ctypes.CDLL(None).prctl(15, b'start.exe', 0, 0, 0)\n\
             subprocess.Popen([sys.executable, '-c', {host:?}, sys.argv[1]]).wait()\n",
        );
        let identity = "/run/yabridge/yabridge-Waves-test";
        let mut child = Command::new("python3")
            .args(["-c", &script, identity])
            .process_group(0)
            .stdout(Stdio::piped())
            .spawn()
            .unwrap();
        let group = child.id() as i32;
        let mut host_pid = String::new();
        std::io::BufReader::new(child.stdout.take().unwrap())
            .read_line(&mut host_pid)
            .unwrap();
        let host_pid = host_pid.trim().parse().unwrap();
        let host_info = process_info(host_pid).unwrap();
        let host_exit = PidFd::open(&host_info).unwrap();
        let (_plugin, mut session) = UnixStream::pair().unwrap();
        let (sent, received) = std::sync::mpsc::channel();
        let supervising = thread::spawn(move || {
            supervise(
                &mut child,
                group,
                &[
                    OsString::from("yabridge-host.exe.so"),
                    OsString::from("vst3"),
                    OsString::from("plugin.dll"),
                    OsString::from(identity),
                ],
                &mut session,
            );
            sent.send(()).unwrap();
        });
        let ended = received.recv_timeout(Duration::from_secs(5));
        let host_ended = host_exit.signalled();

        unsafe {
            kill(-group, SIGKILL);
        }
        supervising.join().unwrap();

        ended.unwrap();
        assert!(host_ended);
    }

    #[test]
    fn a_launcher_still_collecting_its_programs_status_reports_that_status() {
        let program = "import ctypes, time\n\
                       ctypes.CDLL(None).prctl(15, b'reg.exe', 0, 0, 0)\n\
                       time.sleep(0.5)\n";
        let script = format!(
            "import ctypes, subprocess, sys, time\n\
             ctypes.CDLL(None).prctl(15, b'start.exe', 0, 0, 0)\n\
             status = subprocess.Popen([sys.executable, '-c', {program:?}]).wait()\n\
             time.sleep(0.5)\n\
             raise SystemExit(status)\n",
        );
        let mut child = Command::new("python3")
            .args(["-c", &script])
            .process_group(0)
            .spawn()
            .unwrap();
        let group = child.id() as i32;
        let (_client, mut session) = UnixStream::pair().unwrap();

        let ended = supervise(&mut child, group, &[OsString::from("reg")], &mut session);

        assert_eq!((ended.status, ended.why), (0, "the plugin host ended"));
    }

    #[test]
    fn a_job_outlives_its_launcher_while_its_yabridge_host_runs() {
        let directory = std::env::temp_dir().join(format!(
            "cabinet-host-lifetime-{}-{:?}",
            std::process::id(),
            thread::current().id()
        ));
        std::fs::create_dir_all(&directory).unwrap();
        let ready = directory.join("ready");
        let release = directory.join("release");
        let script = format!(
            "import ctypes, os, time\n\
             pid = os.fork()\n\
             if pid: raise SystemExit(0)\n\
             ctypes.CDLL(None).prctl(15, b'yabridge-host.e', 0, 0, 0)\n\
             open({ready:?}, 'w').close()\n\
             while not os.path.exists({release:?}): time.sleep(0.02)\n",
        );
        let mut child = Command::new("python3")
            .args(["-c", &script])
            .process_group(0)
            .spawn()
            .unwrap();
        let group = child.id() as i32;
        let (_plugin, mut session) = UnixStream::pair().unwrap();
        let (sent, received) = std::sync::mpsc::channel();
        let supervising = thread::spawn(move || {
            let ended = supervise(
                &mut child,
                group,
                &[OsString::from("yabridge-host.exe.so")],
                &mut session,
            );
            sent.send((ended.status, ended.why)).unwrap();
        });
        let deadline = Instant::now() + Duration::from_secs(5);

        while !ready.exists() && Instant::now() < deadline {
            thread::sleep(TICK);
        }

        assert!(ready.exists());
        assert!(matches!(
            received.recv_timeout(Duration::from_millis(200)),
            Err(std::sync::mpsc::RecvTimeoutError::Timeout)
        ));
        std::fs::write(&release, "").unwrap();
        assert_eq!(
            received.recv_timeout(Duration::from_secs(5)).unwrap(),
            (0, "the plugin host ended")
        );
        supervising.join().unwrap();
        std::fs::remove_dir_all(directory).unwrap();
    }

    #[test]
    fn a_wine_helper_carrying_the_hosts_socket_does_not_end_the_job_when_it_exits() {
        let directory = std::env::temp_dir().join(format!(
            "cabinet-host-helper-{}-{:?}",
            std::process::id(),
            thread::current().id()
        ));
        std::fs::create_dir_all(&directory).unwrap();
        let ready = directory.join("ready");
        let release = directory.join("release");
        let socket = directory.join("plugin.sock");
        let script = format!(
            "import ctypes, os, subprocess, sys, time\n\
             subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(1)', {socket:?}]).wait()\n\
             pid = os.fork()\n\
             if pid: raise SystemExit(0)\n\
             ctypes.CDLL(None).prctl(15, b'yabridge-host.e', 0, 0, 0)\n\
             open({ready:?}, 'w').close()\n\
             while not os.path.exists({release:?}): time.sleep(0.02)\n",
        );
        let mut child = Command::new("python3")
            .args(["-c", &script])
            .process_group(0)
            .spawn()
            .unwrap();
        let group = child.id() as i32;
        let (_plugin, mut session) = UnixStream::pair().unwrap();
        let (sent, received) = std::sync::mpsc::channel();
        let argv = [
            OsString::from("yabridge-host.exe.so"),
            OsString::from("VST3"),
            OsString::from("plugin.vst3"),
            socket.clone().into_os_string(),
        ];
        let supervising = thread::spawn(move || {
            let ended = supervise(&mut child, group, &argv, &mut session);
            sent.send((ended.status, ended.why)).unwrap();
        });
        let deadline = Instant::now() + Duration::from_secs(5);

        while !ready.exists() && Instant::now() < deadline {
            thread::sleep(TICK);
        }

        assert!(ready.exists());
        assert!(matches!(
            received.recv_timeout(Duration::from_millis(200)),
            Err(std::sync::mpsc::RecvTimeoutError::Timeout)
        ));
        std::fs::write(&release, "").unwrap();
        assert_eq!(
            received.recv_timeout(Duration::from_secs(5)).unwrap(),
            (0, "the plugin host ended")
        );
        supervising.join().unwrap();
        std::fs::remove_dir_all(directory).unwrap();
    }

    #[test]
    fn every_session_file_shares_the_sessions_name() {
        let directory = Path::new("/run/user/1000/yabridge");
        let name = key(OsStr::new("/prefixes/one"));

        assert_eq!(
            paths(directory, &name),
            [
                ("socket", directory.join(format!("{name}.sock"))),
                ("lock", directory.join(format!("{name}.lock"))),
                ("busy", directory.join(format!("{name}.busy"))),
                ("apps", directory.join(format!("{name}.apps"))),
                ("change", directory.join(format!("{name}.change"))),
                ("record", directory.join(format!("{name}.session"))),
                ("log", directory.join(format!("{name}.log"))),
            ]
        );
    }

    #[test]
    fn a_session_records_what_it_runs_and_takes_the_record_away_when_it_retires() {
        let directory = std::env::temp_dir().join(format!("cabinet-record-{}", std::process::id()));
        std::fs::create_dir_all(&directory).unwrap();
        let name = key(OsStr::new("/prefixes/recorded"));
        let record = record_path(&directory, &name);
        let socket = socket_path(&directory, &name);
        std::fs::write(&socket, "").unwrap();

        remember_session(
            &record,
            Some(OsStr::new("/prefixes/recorded")),
            OsStr::new("/runners/soda/bin/wine"),
        );

        assert_eq!(
            std::fs::read_to_string(&record).unwrap(),
            "prefix /prefixes/recorded\nrunner /runners/soda/bin/wine\n"
        );

        let lock = File::create(lock_path(&directory, &name)).unwrap();
        let activity = Mutex::new(Instant::now() - IDLE_GRACE);
        let retired = retire(
            &lock,
            (&socket, file_identity(&socket)),
            (&record, file_identity(&record)),
            &AtomicUsize::new(0),
            &activity,
            || Err(io::Error::from(io::ErrorKind::WouldBlock)),
            || {},
        );

        assert!(matches!(retired, Retirement::Retired));
        assert!(!record.exists());
        assert!(!socket.exists());

        std::fs::remove_dir_all(&directory).unwrap();
    }

    #[test]
    fn a_queued_connection_prevents_session_retirement() {
        let directory = std::env::temp_dir().join(format!(
            "cabinet-queued-session-{}-{:?}",
            std::process::id(),
            thread::current().id()
        ));
        std::fs::create_dir_all(&directory).unwrap();
        let socket = directory.join("session.sock");
        let record = directory.join("session.record");
        let lock = File::create(directory.join("session.lock")).unwrap();
        let listener = UnixListener::bind(&socket).unwrap();
        listener.set_nonblocking(true).unwrap();
        std::fs::write(&record, "session").unwrap();
        let socket_identity = file_identity(&socket);
        let record_identity = file_identity(&record);
        let activity = Mutex::new(Instant::now() - IDLE_GRACE);
        let _client = UnixStream::connect(&socket).unwrap();
        let ended = AtomicUsize::new(0);

        let retired = retire(
            &lock,
            (&socket, socket_identity),
            (&record, record_identity),
            &AtomicUsize::new(0),
            &activity,
            || listener.accept().map(|(stream, _)| stream),
            || {
                ended.store(1, Ordering::SeqCst);
            },
        );

        assert!(matches!(retired, Retirement::Admit(_)));
        assert_eq!(ended.load(Ordering::SeqCst), 0);
        assert!(socket.exists());
        assert!(record.exists());
        std::fs::remove_dir_all(directory).unwrap();
    }

    #[test]
    fn a_session_retires_when_its_directory_has_disappeared() {
        let directory = std::env::temp_dir().join(format!(
            "cabinet-missing-session-{}-{:?}",
            std::process::id(),
            thread::current().id()
        ));
        std::fs::create_dir_all(&directory).unwrap();
        let socket = directory.join("session.sock");
        let record = directory.join("session.record");
        let lock = File::create(directory.join("session.lock")).unwrap();
        std::fs::write(&socket, "").unwrap();
        std::fs::write(&record, "").unwrap();
        let socket_identity = file_identity(&socket);
        let record_identity = file_identity(&record);
        std::fs::remove_dir_all(&directory).unwrap();
        let ended = AtomicUsize::new(0);
        let activity = Mutex::new(Instant::now() - IDLE_GRACE);

        let retired = retire(
            &lock,
            (&socket, socket_identity),
            (&record, record_identity),
            &AtomicUsize::new(0),
            &activity,
            || Err(io::Error::from(io::ErrorKind::WouldBlock)),
            || {
                ended.store(1, Ordering::SeqCst);
            },
        );

        assert!(matches!(retired, Retirement::Retired));
        assert_eq!(ended.load(Ordering::SeqCst), 1);
    }

    #[test]
    fn an_old_session_never_removes_replacement_files() {
        let directory = std::env::temp_dir().join(format!(
            "cabinet-replaced-session-{}-{:?}",
            std::process::id(),
            thread::current().id()
        ));
        std::fs::create_dir_all(&directory).unwrap();
        let socket = directory.join("session.sock");
        let record = directory.join("session.record");
        let lock = File::create(directory.join("session.lock")).unwrap();
        std::fs::write(&socket, "old").unwrap();
        std::fs::write(&record, "old").unwrap();
        let _old_socket = File::open(&socket).unwrap();
        let _old_record = File::open(&record).unwrap();
        let old_socket = file_identity(&socket);
        let old_record = file_identity(&record);
        std::fs::remove_file(&socket).unwrap();
        std::fs::remove_file(&record).unwrap();
        std::fs::write(&socket, "new").unwrap();
        std::fs::write(&record, "new").unwrap();
        let activity = Mutex::new(Instant::now() - IDLE_GRACE);

        assert!(matches!(
            retire(
                &lock,
                (&socket, old_socket),
                (&record, old_record),
                &AtomicUsize::new(0),
                &activity,
                || Err(io::Error::from(io::ErrorKind::WouldBlock)),
                || {},
            ),
            Retirement::Retired
        ));
        assert_eq!(std::fs::read_to_string(&socket).unwrap(), "new");
        assert_eq!(std::fs::read_to_string(&record).unwrap(), "new");

        std::fs::remove_dir_all(directory).unwrap();
    }

    #[test]
    fn a_job_that_cannot_start_answers_its_client_though_nothing_can_take_the_diagnostic() {
        let (client, server) = UnixStream::pair().unwrap();
        let (gone, stderr) = UnixStream::pair().unwrap();
        drop(gone);
        let fd = stderr.as_raw_fd();
        send_job(&client, &encode(&[OsString::from("exit")]), [fd, fd, fd]).unwrap();
        let owned = Mutex::new(Vec::new());
        let variables = Mutex::new(HashSet::new());
        let live = Arc::new(AtomicUsize::new(1));
        let activity = Arc::new(Mutex::new(Instant::now()));

        serve(
            server,
            OsStr::new("/nonexistent/bin/wine"),
            None,
            &owned,
            &variables,
            Job::new(live, activity),
        );

        let mut client = client;
        assert_eq!(read_frame(&mut client).unwrap(), 127i32.to_le_bytes());
    }

    #[test]
    fn a_plugin_host_that_cannot_start_says_why_in_the_prefix_log() {
        let log = wine_log("unstarted");
        let prefix = log.parent().unwrap();
        let (client, server) = UnixStream::pair().unwrap();
        let (_daw, stderr) = UnixStream::pair().unwrap();
        let fd = stderr.as_raw_fd();
        send_job(
            &client,
            &encode(&[OsString::from("/app/yabridge-host.exe.so")]),
            [fd, fd, fd],
        )
        .unwrap();
        let live = Arc::new(AtomicUsize::new(1));
        let activity = Arc::new(Mutex::new(Instant::now()));

        serve(
            server,
            OsStr::new("/nonexistent/bin/wine"),
            Some(prefix.as_os_str()),
            &Mutex::new(Vec::new()),
            &Mutex::new(HashSet::new()),
            Job::new(live, activity),
        );

        let written = untimed(&log);
        assert_eq!(written[0], "[cabinet] started /app/yabridge-host.exe.so");
        assert!(written[1].starts_with("[cabinet] cannot start Wine \"/nonexistent/bin/wine\""));
        assert_eq!(
            written[2],
            "[cabinet] ended with status 127: Wine could not be started"
        );
    }

    #[test]
    fn a_diagnostic_the_job_can_no_longer_take_is_dropped_rather_than_fatal() {
        let (reader, writer) = UnixStream::pair().unwrap();
        let spare = Spare::of(writer.as_raw_fd()).expect("the job's error stream can be copied");
        drop(reader);
        drop(writer);

        spare.tell("cabinet-wine: cannot start Wine");

        assert!(Spare::of(-1).is_none());
    }

    struct Closed;

    impl Write for Closed {
        fn write(&mut self, _: &[u8]) -> io::Result<usize> {
            Err(io::ErrorKind::BrokenPipe.into())
        }

        fn flush(&mut self) -> io::Result<()> {
            Ok(())
        }
    }

    fn wine_log(name: &str) -> PathBuf {
        let directory =
            std::env::temp_dir().join(format!("cabinet-wine-log-{name}-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&directory);
        std::fs::create_dir_all(&directory).unwrap();
        directory.join(crate::WINE_LOG)
    }

    #[test]
    fn only_a_plugin_host_has_its_output_kept_in_the_prefix() {
        assert!(hosts_plugin(&["/app/yabridge-host.exe.so".into()]));
        assert!(hosts_plugin(&["/app/yabridge-host-32.exe.so".into()]));
        assert!(!hosts_plugin(&["winecfg".into()]));
        assert!(!hosts_plugin(&[]));
    }

    #[test]
    fn the_daw_gets_all_of_a_hosts_output_when_the_log_cannot_be_written() {
        let mut forwarded = Vec::new();

        copy(
            &b"terminate called\n"[..],
            &mut forwarded,
            Path::new("/nonexistent/.cabinet-wine.log"),
            "Splice INSTRUMENT",
        );

        assert_eq!(forwarded, b"terminate called\n");
    }

    fn untimed(log: &Path) -> Vec<String> {
        std::fs::read_to_string(log)
            .unwrap()
            .lines()
            .map(|line| line.split_once(" UTC ").unwrap().1.to_string())
            .collect()
    }

    #[test]
    fn a_hosts_output_is_still_kept_after_the_daw_closes_its_end() {
        let log = wine_log("closed");

        copy(&b"one\ntwo\n"[..], Closed, &log, "Splice INSTRUMENT");

        assert_eq!(
            untimed(&log),
            ["[Splice INSTRUMENT] one", "[Splice INSTRUMENT] two"]
        );
    }

    #[test]
    fn a_line_split_across_reads_is_logged_whole_and_an_unfinished_one_at_the_end() {
        let log = wine_log("split");
        let chunks = Read::chain(&b"err:on"[..], &b"e\nlast"[..]);

        copy(chunks, Vec::new(), &log, "Splice INSTRUMENT");

        assert_eq!(
            untimed(&log),
            ["[Splice INSTRUMENT] err:one", "[Splice INSTRUMENT] last"]
        );
    }

    #[test]
    fn a_hosts_lines_are_tagged_with_the_plugin_it_loads() {
        let argv: Vec<OsString> = [
            "/app/yabridge-host.exe.so",
            "VST3",
            "/prefixes/splice/drive_c/Program Files/Common Files/VST3/Splice INSTRUMENT.vst3",
        ]
        .map(OsString::from)
        .to_vec();

        assert_eq!(plugin_name(&argv), "Splice INSTRUMENT");
        assert_eq!(plugin_name(&argv[..1]), "plugin host");
    }

    #[test]
    fn the_log_stops_growing_at_its_limit() {
        let log = wine_log("limit");
        File::create(&log).unwrap().set_len(WINE_LOG_LIMIT).unwrap();

        append(&log, b"more");

        assert_eq!(std::fs::metadata(&log).unwrap().len(), WINE_LOG_LIMIT);
    }

    #[test]
    fn the_previous_sessions_log_is_kept_beside_the_new_one() {
        let log = wine_log("rotate");
        std::fs::write(&log, "the run that froze\n").unwrap();

        rotate(&log);
        record(&log, "started yabridge-host.exe");

        let mut older = log.as_os_str().to_os_string();
        older.push(".1");
        assert_eq!(
            std::fs::read_to_string(older).unwrap(),
            "the run that froze\n"
        );
        assert_eq!(untimed(&log), ["[cabinet] started yabridge-host.exe"]);
    }

    #[test]
    fn a_hosts_output_reaches_both_the_daw_and_the_log() {
        let log = wine_log("tee");
        let (daw, from_job) = UnixStream::pair().unwrap();
        let mut job = File::from(tee(
            OwnedFd::from(from_job),
            log.clone(),
            "Splice INSTRUMENT".to_string(),
        ));

        job.write_all(b"0024:fixme:ole:RevokeDragDrop\n").unwrap();
        drop(job);
        let mut seen = String::new();
        (&daw).read_to_string(&mut seen).unwrap();

        assert_eq!(seen, "0024:fixme:ole:RevokeDragDrop\n");
        assert_eq!(
            untimed(&log),
            ["[Splice INSTRUMENT] 0024:fixme:ole:RevokeDragDrop"]
        );
    }

    #[test]
    fn a_host_writing_to_a_file_keeps_that_file_as_its_stream() {
        let log = wine_log("file");
        let output = log.with_file_name("plugin-output.log");
        let mut job = File::from(tee(
            OwnedFd::from(File::create(&output).unwrap()),
            log.clone(),
            "VG-SPARKLE2".to_string(),
        ));

        job.write_all(b"initializing UJAM Lib\n").unwrap();

        assert!(job.metadata().unwrap().is_file());
        assert_eq!(
            std::fs::read_to_string(&output).unwrap(),
            "initializing UJAM Lib\n"
        );
        assert!(!log.exists());
    }
}
