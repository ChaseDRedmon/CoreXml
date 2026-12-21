use std::env;
use std::fs;
use std::path::PathBuf;

pub const DEFAULT_RUNTIME: &str = env!("PUBMED_RUST_RUNTIME");

pub const FNV1A_OFFSET_BASIS: u64 = 0xcbf2_9ce4_8422_2325;
pub const FNV1A_PRIME: u64 = 0x0000_0100_0000_01b3;

#[derive(Debug, Clone)]
pub struct CliArgs {
    pub engine: String,
    pub runtime: String,
    pub file: PathBuf,
    pub tier: u32,
    pub workload: String,
    pub warmup: usize,
    pub iters: usize,
    pub threads: usize,
    pub verify: bool,
}

impl CliArgs {
    pub fn parse(default_engine: &str) -> Result<Self, String> {
        let mut engine: Option<String> = None;
        let mut runtime: Option<String> = None;
        let mut file: Option<PathBuf> = None;
        let mut tier: Option<u32> = None;
        let mut workload: Option<String> = None;
        let mut warmup: usize = 3;
        let mut iters: usize = 20;
        let mut threads: usize = 1;
        let mut verify = false;

        let mut args = env::args().skip(1);
        while let Some(arg) = args.next() {
            match arg.as_str() {
                "--engine" => {
                    engine = Some(args.next().ok_or("--engine requires a value")?);
                }
                "--runtime-label" => {
                    runtime = Some(args.next().ok_or("--runtime-label requires a value")?);
                }
                "--file" => {
                    file = Some(PathBuf::from(args.next().ok_or("--file requires a value")?));
                }
                "--tier" => {
                    let v = args.next().ok_or("--tier requires a value")?;
                    let t: u32 = v
                        .parse()
                        .map_err(|_| format!("invalid --tier value: {v}"))?;
                    if !(1..=3).contains(&t) {
                        return Err(format!("--tier must be 1, 2, or 3, got {t}"));
                    }
                    tier = Some(t);
                }
                "--workload" => {
                    let v = args.next().ok_or("--workload requires a value")?;
                    match v.as_str() {
                        "scan" | "q1" | "q2" | "q3" | "all" => workload = Some(v),
                        _ => return Err(format!("invalid --workload value: {v}")),
                    }
                }
                "--warmup" => {
                    let v = args.next().ok_or("--warmup requires a value")?;
                    warmup = v
                        .parse()
                        .map_err(|_| format!("invalid --warmup value: {v}"))?;
                }
                "--iters" => {
                    let v = args.next().ok_or("--iters requires a value")?;
                    iters = v
                        .parse()
                        .map_err(|_| format!("invalid --iters value: {v}"))?;
                    if iters == 0 {
                        return Err("--iters must be >= 1".to_string());
                    }
                }
                "--threads" => {
                    let v = args.next().ok_or("--threads requires a value")?;
                    threads = v
                        .parse()
                        .map_err(|_| format!("invalid --threads value: {v}"))?;
                    if threads == 0 {
                        return Err("--threads must be >= 1".to_string());
                    }
                }
                "--verify" => {
                    verify = true;
                }
                "--help" | "-h" => {
                    return Err(
                        "Usage: --engine <name> --file <path> --tier <1|2|3> \
                         [--workload <scan|q1|q2|q3|all>] [--warmup <3>] [--iters <20>] \
                         [--threads <1>] [--runtime-label <label>] [--verify]"
                            .to_string(),
                    );
                }
                other => {
                    return Err(format!("unknown argument: {other}"));
                }
            }
        }

        let file = file.ok_or("missing required --file <path>")?;
        let tier = tier.ok_or("missing required --tier <1|2|3>")?;
        let workload = workload.unwrap_or_else(|| {
            if tier == 2 {
                "all".to_string()
            } else {
                "scan".to_string()
            }
        });

        if verify {
            warmup = 0;
            iters = 1;
        }

        Ok(Self {
            engine: engine.unwrap_or_else(|| default_engine.to_string()),
            runtime: runtime.unwrap_or_else(|| DEFAULT_RUNTIME.to_string()),
            file,
            tier,
            workload,
            warmup,
            iters,
            threads,
            verify,
        })
    }
}

pub fn load_file_to_ram(path: &PathBuf) -> Result<Vec<u8>, String> {
    fs::read(path).map_err(|e| format!("failed to read {}: {e}", path.display()))
}

#[derive(Debug, Clone, Copy)]
pub struct Fnv1aHasher {
    hash: u64,
    bytes: u64,
}

impl Default for Fnv1aHasher {
    #[inline]
    fn default() -> Self {
        Self::new()
    }
}

impl Fnv1aHasher {
    #[inline]
    pub const fn new() -> Self {
        Self {
            hash: FNV1A_OFFSET_BASIS,
            bytes: 0,
        }
    }

    #[inline]
    pub fn update_byte(&mut self, b: u8) {
        self.hash ^= b as u64;
        self.hash = self.hash.wrapping_mul(FNV1A_PRIME);
        self.bytes += 1;
    }

    #[inline]
    pub fn update_raw(&mut self, bytes: &[u8]) {
        let mut h = self.hash;
        for &b in bytes {
            h ^= b as u64;
            h = h.wrapping_mul(FNV1A_PRIME);
        }
        self.hash = h;
        self.bytes += bytes.len() as u64;
    }

    /// Hash raw XML text/CDATA bytes applying XML 1.0 §2.11 EOL normalization
    /// (`\r\n` -> `\n` and standalone `\r` -> `\n`).
    #[inline]
    pub fn update_eol_normalized(&mut self, bytes: &[u8]) {
        if memchr::memchr(b'\r', bytes).is_none() {
            self.update_raw(bytes);
            return;
        }
        let mut i = 0;
        let mut h = self.hash;
        let mut count = self.bytes;
        while i < bytes.len() {
            let b = bytes[i];
            if b == b'\r' {
                h ^= b'\n' as u64;
                h = h.wrapping_mul(FNV1A_PRIME);
                count += 1;
                if i + 1 < bytes.len() && bytes[i + 1] == b'\n' {
                    i += 2;
                    continue;
                }
            } else {
                h ^= b as u64;
                h = h.wrapping_mul(FNV1A_PRIME);
                count += 1;
            }
            i += 1;
        }
        self.hash = h;
        self.bytes = count;
    }

    #[inline]
    pub const fn hash(&self) -> u64 {
        self.hash
    }

    #[inline]
    pub const fn byte_count(&self) -> u64 {
        self.bytes
    }
}

#[inline]
pub fn has_non_xml_whitespace(bytes: &[u8]) -> bool {
    bytes
        .iter()
        .any(|&b| !matches!(b, b' ' | b'\t' | b'\r' | b'\n'))
}

#[derive(Debug, Clone, Copy, Default)]
pub struct Tier1Counts {
    pub element_count: u64,
    pub attribute_count: u64,
    pub text_node_count: u64,
    pub total_text_bytes: u64,
    pub non_ws_text_node_count: u64,
    pub non_ws_text_bytes: u64,
}

impl Tier1Counts {
    #[inline]
    pub fn add_assign(&mut self, other: &Self) {
        self.element_count += other.element_count;
        self.attribute_count += other.attribute_count;
        self.text_node_count += other.text_node_count;
        self.total_text_bytes += other.total_text_bytes;
        self.non_ws_text_node_count += other.non_ws_text_node_count;
        self.non_ws_text_bytes += other.non_ws_text_bytes;
    }
}

#[derive(Debug, Clone, Copy)]
pub struct Q3Result {
    pub abstract_count: u64,
    pub text_bytes: u64,
    pub fnv1a: u64,
}

#[derive(Debug, Clone, Default)]
pub struct VerifyPayload {
    pub element_count: Option<u64>,
    pub attribute_count: Option<u64>,
    pub tag_count: Option<u64>,
    pub text_node_count: Option<u64>,
    pub total_text_bytes: Option<u64>,
    pub non_ws_text_node_count: Option<u64>,
    pub non_ws_text_bytes: Option<u64>,
    pub text_bytes_mode: Option<&'static str>,
    pub q1_mesh_heading_count: Option<u64>,
    pub q2_major_descriptor_count: Option<u64>,
    pub q3_abstract_count: Option<u64>,
    pub q3_text_bytes: Option<u64>,
    pub q3_fnv1a: Option<u64>,
}

impl VerifyPayload {
    pub fn from_tier1(counts: Tier1Counts, text_bytes_mode: &'static str) -> Self {
        Self {
            element_count: Some(counts.element_count),
            attribute_count: Some(counts.attribute_count),
            text_node_count: Some(counts.text_node_count),
            total_text_bytes: Some(counts.total_text_bytes),
            non_ws_text_node_count: Some(counts.non_ws_text_node_count),
            non_ws_text_bytes: Some(counts.non_ws_text_bytes),
            text_bytes_mode: Some(text_bytes_mode),
            ..Self::default()
        }
    }

    pub fn from_q1(count: u64) -> Self {
        Self {
            q1_mesh_heading_count: Some(count),
            ..Self::default()
        }
    }

    pub fn from_q2(count: u64) -> Self {
        Self {
            q2_major_descriptor_count: Some(count),
            ..Self::default()
        }
    }

    pub fn from_q3(res: Q3Result) -> Self {
        Self {
            q3_abstract_count: Some(res.abstract_count),
            q3_text_bytes: Some(res.text_bytes),
            q3_fnv1a: Some(res.fnv1a),
            ..Self::default()
        }
    }

    fn write_json(&self, out: &mut String) {
        use std::fmt::Write;
        out.push('{');
        let mut first = true;
        macro_rules! push_u64 {
            ($k:literal, $v:expr) => {
                if let Some(val) = $v {
                    if !first {
                        out.push(',');
                    }
                    first = false;
                    let _ = write!(out, "\"{}\":{}", $k, val);
                }
            };
        }
        push_u64!("element_count", self.element_count);
        push_u64!("attribute_count", self.attribute_count);
        push_u64!("tag_count", self.tag_count);
        push_u64!("text_node_count", self.text_node_count);
        push_u64!("total_text_bytes", self.total_text_bytes);
        push_u64!("non_ws_text_node_count", self.non_ws_text_node_count);
        push_u64!("non_ws_text_bytes", self.non_ws_text_bytes);
        if let Some(mode) = self.text_bytes_mode {
            if !first {
                out.push(',');
            }
            first = false;
            let _ = write!(out, "\"text_bytes_mode\":\"{}\"", mode);
        }
        push_u64!("q1_mesh_heading_count", self.q1_mesh_heading_count);
        push_u64!("q2_major_descriptor_count", self.q2_major_descriptor_count);
        push_u64!("q3_abstract_count", self.q3_abstract_count);
        push_u64!("q3_text_bytes", self.q3_text_bytes);
        if let Some(hash) = self.q3_fnv1a {
            if !first {
                out.push(',');
            }
            let _ = write!(out, "\"q3_fnv1a\":\"0x{:016x}\"", hash);
        }
        out.push('}');
    }
}

#[derive(Debug, Clone, Copy)]
pub struct TimingStats {
    pub min_ms: f64,
    pub median_ms: f64,
    pub p95_ms: f64,
    pub gib_per_s: f64,
    pub gb_per_s: f64,
}

pub fn compute_stats(samples_ms: &[f64], file_bytes: usize) -> TimingStats {
    assert!(!samples_ms.is_empty());
    let mut sorted = samples_ms.to_vec();
    sorted.sort_by(|a, b| a.total_cmp(b));
    let n = sorted.len();
    let min_ms = sorted[0];
    let median_ms = if n % 2 == 1 {
        sorted[n / 2]
    } else {
        (sorted[n / 2 - 1] + sorted[n / 2]) * 0.5
    };
    let p95_rank = ((0.95 * n as f64).ceil() as isize - 1).max(0) as usize;
    let p95_ms = sorted[p95_rank.min(n - 1)];

    let secs = median_ms / 1000.0;
    let (gib_per_s, gb_per_s) = if secs > 0.0 {
        (
            file_bytes as f64 / 1_073_741_824.0 / secs,
            file_bytes as f64 / 1_000_000_000.0 / secs,
        )
    } else {
        (0.0, 0.0)
    };

    TimingStats {
        min_ms,
        median_ms,
        p95_ms,
        gib_per_s,
        gb_per_s,
    }
}

pub fn peak_rss_kb() -> u64 {
    // Prefer /proc/self/status VmHWM on Linux (reset cleanly across execve, unlike
    // getrusage(RUSAGE_SELF).ru_maxrss which can inherit a parent Python runner's RSS).
    if let Ok(status) = fs::read_to_string("/proc/self/status") {
        for line in status.lines() {
            if let Some(rest) = line.strip_prefix("VmHWM:") {
                if let Some(kb_str) = rest.split_whitespace().next() {
                    if let Ok(kb) = kb_str.parse::<u64>() {
                        if kb > 0 {
                            return kb;
                        }
                    }
                }
            }
        }
    }
    let mut usage = std::mem::MaybeUninit::<libc::rusage>::zeroed();
    let rc = unsafe { libc::getrusage(libc::RUSAGE_SELF, usage.as_mut_ptr()) };
    if rc == 0 {
        let ru = unsafe { usage.assume_init() };
        if ru.ru_maxrss > 0 {
            return ru.ru_maxrss as u64;
        }
    }
    0
}

fn escape_json_str(s: &str, out: &mut String) {
    out.push('"');
    for ch in s.chars() {
        match ch {
            '"' => out.push_str("\\\""),
            '\\' => out.push_str("\\\\"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            c if (c as u32) < 0x20 => {
                use std::fmt::Write;
                let _ = write!(out, "\\u{:04x}", c as u32);
            }
            c => out.push(c),
        }
    }
    out.push('"');
}

pub struct JsonReport<'a> {
    pub engine: &'a str,
    pub runtime: &'a str,
    pub tier: u32,
    pub workload: &'a str,
    pub phase: &'a str,
    pub threads: usize,
    pub file_bytes: usize,
    pub warmup: usize,
    pub iters: usize,
    pub stats: TimingStats,
    pub peak_rss_kb: u64,
    pub doctype_prolog_skipped: bool,
    pub verify: &'a VerifyPayload,
}

pub fn emit_json_line(r: &JsonReport<'_>) {
    use std::fmt::Write;
    let mut out = String::with_capacity(512);
    out.push('{');
    out.push_str("\"engine\":");
    escape_json_str(r.engine, &mut out);
    out.push_str(",\"runtime\":");
    escape_json_str(r.runtime, &mut out);
    let _ = write!(
        out,
        ",\"tier\":{},\"workload\":\"{}\",\"phase\":\"{}\",\"threads\":{},\"file_bytes\":{},\"warmup\":{},\"iters\":{},\"median_ms\":{:.6},\"min_ms\":{:.6},\"p95_ms\":{:.6},\"gib_per_s\":{:.6},\"gb_per_s\":{:.6},\"peak_rss_kb\":{},\"managed_alloc_bytes\":null,\"doctype_prolog_skipped\":{},\"verify\":",
        r.tier,
        r.workload,
        r.phase,
        r.threads,
        r.file_bytes,
        r.warmup,
        r.iters,
        r.stats.median_ms,
        r.stats.min_ms,
        r.stats.p95_ms,
        r.stats.gib_per_s,
        r.stats.gb_per_s,
        r.peak_rss_kb,
        r.doctype_prolog_skipped,
    );
    r.verify.write_json(&mut out);
    out.push('}');
    println!("{out}");
}
