use pubmed_xml_bench::{
    compute_stats, emit_json_line, has_non_xml_whitespace, load_file_to_ram, peak_rss_kb, CliArgs,
    Fnv1aHasher, JsonReport, Q3Result, Tier1Counts, VerifyPayload,
};
use quick_xml::events::Event;
use quick_xml::Reader;
use rayon::prelude::*;
use std::hint::black_box;
use std::process;
use std::time::Instant;

const ARTICLE_OPEN_PREFIX: &[u8] = b"<PubmedArticle";
const ROOT_CLOSE_TAG: &[u8] = b"</PubmedArticleSet>";

#[inline]
fn flush_text_run(counts: &mut Tier1Counts, run_bytes: &mut u64, run_has_non_ws: &mut bool) {
    if *run_bytes > 0 {
        counts.text_node_count += 1;
        counts.total_text_bytes += *run_bytes;
        if *run_has_non_ws {
            counts.non_ws_text_node_count += 1;
            counts.non_ws_text_bytes += *run_bytes;
        }
        *run_bytes = 0;
        *run_has_non_ws = false;
    }
}

fn scan_slice(slice: &[u8], initial_depth: usize) -> Result<Tier1Counts, String> {
    let mut reader = Reader::from_reader(slice);
    reader.config_mut().check_end_names = true;

    let mut counts = Tier1Counts::default();
    let mut depth = initial_depth;
    let mut run_bytes: u64 = 0;
    let mut run_has_non_ws = false;

    loop {
        match reader.read_event() {
            Ok(Event::Start(e)) => {
                flush_text_run(&mut counts, &mut run_bytes, &mut run_has_non_ws);
                counts.element_count += 1;
                for attr in e.attributes() {
                    let _ = attr.map_err(|err| format!("attribute error: {err}"))?;
                    counts.attribute_count += 1;
                }
                depth += 1;
            }
            Ok(Event::Empty(e)) => {
                flush_text_run(&mut counts, &mut run_bytes, &mut run_has_non_ws);
                counts.element_count += 1;
                for attr in e.attributes() {
                    let _ = attr.map_err(|err| format!("attribute error: {err}"))?;
                    counts.attribute_count += 1;
                }
            }
            Ok(Event::End(_)) => {
                flush_text_run(&mut counts, &mut run_bytes, &mut run_has_non_ws);
                depth = depth.saturating_sub(1);
            }
            Ok(Event::Text(e)) => {
                if depth >= 1 {
                    let bytes = e.as_bytes();
                    if !bytes.is_empty() {
                        run_bytes += bytes.len() as u64;
                        if !run_has_non_ws {
                            run_has_non_ws = has_non_xml_whitespace(bytes);
                        }
                    }
                }
            }
            Ok(Event::GeneralRef(e)) => {
                if depth >= 1 {
                    // Raw XML byte length of &<name>;
                    run_bytes += (e.len() + 2) as u64;
                    run_has_non_ws = true;
                }
            }
            Ok(Event::CData(e)) => {
                flush_text_run(&mut counts, &mut run_bytes, &mut run_has_non_ws);
                if depth >= 1 {
                    let bytes = e.as_bytes();
                    if !bytes.is_empty() {
                        counts.text_node_count += 1;
                        counts.total_text_bytes += bytes.len() as u64;
                        if has_non_xml_whitespace(bytes) {
                            counts.non_ws_text_node_count += 1;
                            counts.non_ws_text_bytes += bytes.len() as u64;
                        }
                    }
                }
            }
            Ok(Event::Comment(_))
            | Ok(Event::PI(_))
            | Ok(Event::Decl(_))
            | Ok(Event::DocType(_)) => {
                flush_text_run(&mut counts, &mut run_bytes, &mut run_has_non_ws);
            }
            Ok(Event::Eof) => {
                flush_text_run(&mut counts, &mut run_bytes, &mut run_has_non_ws);
                break;
            }
            Err(err) => {
                return Err(format!(
                    "quick-xml parse error at position {}: {err}",
                    reader.error_position()
                ));
            }
        }
    }

    Ok(counts)
}

#[inline]
fn is_article_open_at(buf: &[u8], pos: usize) -> bool {
    let end = pos + ARTICLE_OPEN_PREFIX.len();
    if end >= buf.len() {
        return false;
    }
    if &buf[pos..end] != ARTICLE_OPEN_PREFIX {
        return false;
    }
    matches!(buf[end], b'>' | b' ' | b'\t' | b'\r' | b'\n')
}

fn find_next_article(buf: &[u8], from: usize, limit: usize) -> Option<usize> {
    if from >= limit {
        return None;
    }
    let slice = &buf[from..limit];
    for rel in memchr::memchr_iter(b'<', slice) {
        let abs = from + rel;
        if is_article_open_at(buf, abs) {
            return Some(abs);
        }
    }
    None
}

fn find_last_root_close(buf: &[u8]) -> Option<usize> {
    let needle_len = ROOT_CLOSE_TAG.len();
    if buf.len() < needle_len {
        return None;
    }
    // Search backward from EOF for </PubmedArticleSet>
    for rel in memchr::memrchr_iter(b'<', &buf[..=buf.len() - needle_len]) {
        if &buf[rel..rel + needle_len] == ROOT_CLOSE_TAG {
            return Some(rel);
        }
    }
    None
}

fn scan_parallel_pubmed(
    buf: &[u8],
    threads: usize,
    pool: &rayon::ThreadPool,
) -> Result<Tier1Counts, String> {
    if threads <= 1 {
        return scan_slice(buf, 0);
    }

    let Some(root_end) = find_last_root_close(buf) else {
        return scan_slice(buf, 0);
    };
    let Some(first_art) = find_next_article(buf, 0, root_end) else {
        return scan_slice(buf, 0);
    };

    let body_len = root_end - first_art;
    let mut cuts = Vec::with_capacity(threads + 1);
    cuts.push(first_art);
    for i in 1..threads {
        let target = first_art + (body_len * i) / threads;
        let search_from = target.max(*cuts.last().unwrap() + 1);
        if let Some(pos) = find_next_article(buf, search_from, root_end) {
            if pos > *cuts.last().unwrap() && pos < root_end {
                cuts.push(pos);
            }
        }
    }
    cuts.push(root_end);

    if cuts.len() <= 2 {
        return scan_slice(buf, 0);
    }

    let mut total = scan_slice(&buf[..first_art], 0)?;

    let chunk_ranges: Vec<(usize, usize)> = cuts.windows(2).map(|w| (w[0], w[1])).collect();
    let chunk_results: Result<Vec<Tier1Counts>, String> = pool.install(|| {
        chunk_ranges
            .par_iter()
            .map(|&(start, end)| scan_slice(&buf[start..end], 1))
            .collect()
    });

    for c in chunk_results? {
        total.add_assign(&c);
    }

    Ok(total)
}

fn run_q1(buf: &[u8]) -> Result<u64, String> {
    let mut reader = Reader::from_reader(buf);
    reader.config_mut().check_end_names = true;
    let mut count: u64 = 0;

    loop {
        match reader.read_event() {
            Ok(Event::Start(e)) | Ok(Event::Empty(e)) => {
                if e.name().as_ref() == "MeshHeading" {
                    count += 1;
                }
            }
            Ok(Event::Eof) => break,
            Ok(_) => {}
            Err(err) => {
                return Err(format!(
                    "quick-xml Q1 error at position {}: {err}",
                    reader.error_position()
                ));
            }
        }
    }

    Ok(count)
}

fn run_q2(buf: &[u8]) -> Result<u64, String> {
    let mut reader = Reader::from_reader(buf);
    reader.config_mut().check_end_names = true;
    let mut count: u64 = 0;

    loop {
        match reader.read_event() {
            Ok(Event::Start(e)) | Ok(Event::Empty(e)) => {
                if e.name().as_ref() == "DescriptorName" {
                    for attr in e.attributes() {
                        let attr = attr.map_err(|err| format!("attribute error: {err}"))?;
                        if attr.key.as_ref() == "MajorTopicYN" {
                            let val: &str = attr.value.as_ref();
                            let is_y = if val == "Y" {
                                true
                            } else if memchr::memchr(b'&', val.as_bytes()).is_some() {
                                attr.normalized_value(quick_xml::XmlVersion::Explicit1_0)
                                    .map_err(|err| format!("attr unescape error: {err}"))?
                                    .as_ref()
                                    == "Y"
                            } else {
                                false
                            };
                            if is_y {
                                count += 1;
                            }
                            break;
                        }
                    }
                }
            }
            Ok(Event::Eof) => break,
            Ok(_) => {}
            Err(err) => {
                return Err(format!(
                    "quick-xml Q2 error at position {}: {err}",
                    reader.error_position()
                ));
            }
        }
    }

    Ok(count)
}

fn run_q3(buf: &[u8]) -> Result<Q3Result, String> {
    let mut reader = Reader::from_reader(buf);
    reader.config_mut().check_end_names = true;

    let mut abstract_count: u64 = 0;
    let mut in_abstract_depth: u32 = 0;
    let mut hasher = Fnv1aHasher::new();

    loop {
        match reader.read_event() {
            Ok(Event::Start(e)) => {
                if e.name().as_ref() == "AbstractText" {
                    abstract_count += 1;
                    in_abstract_depth += 1;
                }
            }
            Ok(Event::Empty(e)) => {
                if e.name().as_ref() == "AbstractText" {
                    abstract_count += 1;
                }
            }
            Ok(Event::End(e)) => {
                if in_abstract_depth > 0 && e.name().as_ref() == "AbstractText" {
                    in_abstract_depth -= 1;
                }
            }
            Ok(Event::Text(e)) => {
                if in_abstract_depth > 0 {
                    hasher.update_eol_normalized(e.as_bytes());
                }
            }
            Ok(Event::CData(e)) => {
                if in_abstract_depth > 0 {
                    hasher.update_eol_normalized(e.as_bytes());
                }
            }
            Ok(Event::GeneralRef(e)) => {
                if in_abstract_depth > 0 {
                    match &*e {
                        "amp" => hasher.update_byte(b'&'),
                        "lt" => hasher.update_byte(b'<'),
                        "gt" => hasher.update_byte(b'>'),
                        "apos" => hasher.update_byte(b'\''),
                        "quot" => hasher.update_byte(b'"'),
                        _ => {
                            if let Some(ch) = e
                                .resolve_char_ref()
                                .map_err(|err| format!("char ref error: {err}"))?
                            {
                                let mut utf8_buf = [0u8; 4];
                                hasher.update_raw(ch.encode_utf8(&mut utf8_buf).as_bytes());
                            } else {
                                hasher.update_byte(b'&');
                                hasher.update_raw(e.as_bytes());
                                hasher.update_byte(b';');
                            }
                        }
                    }
                }
            }
            Ok(Event::Eof) => break,
            Ok(_) => {}
            Err(err) => {
                return Err(format!(
                    "quick-xml Q3 error at position {}: {err}",
                    reader.error_position()
                ));
            }
        }
    }

    Ok(Q3Result {
        abstract_count,
        text_bytes: hasher.byte_count(),
        fnv1a: hasher.hash(),
    })
}

fn bench_single_phase<T, F>(
    args: &CliArgs,
    workload: &str,
    threads: usize,
    file_bytes: usize,
    mut run_once: F,
    make_verify: impl Fn(T) -> VerifyPayload,
) -> Result<(), String>
where
    F: FnMut() -> Result<T, String>,
{
    for _ in 0..args.warmup {
        let res = run_once()?;
        black_box(res);
    }

    let mut samples = Vec::with_capacity(args.iters);
    let mut last_res: Option<T> = None;

    for _ in 0..args.iters {
        let t0 = Instant::now();
        let res = run_once()?;
        let elapsed_ms = t0.elapsed().as_secs_f64() * 1000.0;
        samples.push(elapsed_ms);
        last_res = Some(black_box(res));
    }

    let verify = make_verify(last_res.expect("iters >= 1"));
    let stats = compute_stats(&samples, file_bytes);
    emit_json_line(&JsonReport {
        engine: "quick-xml",
        runtime: &args.runtime,
        tier: args.tier,
        workload,
        phase: "total",
        threads,
        file_bytes,
        warmup: args.warmup,
        iters: args.iters,
        stats,
        peak_rss_kb: peak_rss_kb(),
        doctype_prolog_skipped: false,
        verify: &verify,
    });
    Ok(())
}

fn main() {
    let args = match CliArgs::parse("quick-xml") {
        Ok(a) => a,
        Err(msg) => {
            eprintln!("{msg}");
            process::exit(2);
        }
    };

    if args.engine != "quick-xml" {
        eprintln!(
            "quickxml_bench only supports --engine quick-xml (got {})",
            args.engine
        );
        process::exit(2);
    }

    let buf = match load_file_to_ram(&args.file) {
        Ok(b) => b,
        Err(e) => {
            eprintln!("{e}");
            process::exit(1);
        }
    };
    let file_bytes = buf.len();

    let result = match args.tier {
        1 => {
            if args.workload != "scan" && args.workload != "all" {
                Err(format!(
                    "tier 1 only supports --workload scan (got {})",
                    args.workload
                ))
            } else {
                bench_single_phase(
                    &args,
                    "scan",
                    1,
                    file_bytes,
                    || scan_slice(&buf, 0),
                    |counts| VerifyPayload::from_tier1(counts, "raw"),
                )
            }
        }
        2 => {
            let workloads: &[&str] = match args.workload.as_str() {
                "all" => &["q1", "q2", "q3"],
                "q1" => &["q1"],
                "q2" => &["q2"],
                "q3" => &["q3"],
                other => {
                    eprintln!("tier 2 does not support --workload {other}");
                    process::exit(2);
                }
            };
            let mut res = Ok(());
            for &w in workloads {
                res = match w {
                    "q1" => bench_single_phase(
                        &args,
                        "q1",
                        1,
                        file_bytes,
                        || run_q1(&buf),
                        VerifyPayload::from_q1,
                    ),
                    "q2" => bench_single_phase(
                        &args,
                        "q2",
                        1,
                        file_bytes,
                        || run_q2(&buf),
                        VerifyPayload::from_q2,
                    ),
                    "q3" => bench_single_phase(
                        &args,
                        "q3",
                        1,
                        file_bytes,
                        || run_q3(&buf),
                        VerifyPayload::from_q3,
                    ),
                    _ => unreachable!(),
                };
                if res.is_err() {
                    break;
                }
            }
            res
        }
        3 => {
            if args.workload != "scan" && args.workload != "all" {
                Err(format!(
                    "tier 3 only supports --workload scan (got {})",
                    args.workload
                ))
            } else {
                let pool = match rayon::ThreadPoolBuilder::new()
                    .num_threads(args.threads)
                    .build()
                {
                    Ok(p) => p,
                    Err(e) => {
                        eprintln!("failed to create rayon thread pool: {e}");
                        process::exit(1);
                    }
                };
                bench_single_phase(
                    &args,
                    "scan",
                    args.threads,
                    file_bytes,
                    || scan_parallel_pubmed(&buf, args.threads, &pool),
                    |counts| VerifyPayload::from_tier1(counts, "raw"),
                )
            }
        }
        _ => unreachable!(),
    };

    if let Err(e) = result {
        eprintln!("{e}");
        process::exit(1);
    }
}
