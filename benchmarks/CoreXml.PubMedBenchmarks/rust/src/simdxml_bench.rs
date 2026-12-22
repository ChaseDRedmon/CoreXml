use pubmed_xml_bench::{
    compute_stats, emit_json_line, load_file_to_ram, peak_rss_kb, CliArgs, Fnv1aHasher, JsonReport,
    Q3Result, VerifyPayload,
};
use simdxml::index::TagType;
use simdxml::xpath::XPathNode;
use simdxml::{CompiledXPath, XmlIndex};
use std::hint::black_box;
use std::process;
use std::time::Instant;

const Q1_XPATH: &str = "//MeshHeading";
const Q2_XPATH: &str = "//DescriptorName[@MajorTopicYN='Y']";
const Q3_XPATH: &str = "//AbstractText";

fn count_elements_in_index(index: &XmlIndex<'_>) -> u64 {
    let mut elements: u64 = 0;
    for i in 0..index.tag_count() {
        let tt = index.tag_type(i);
        if tt == TagType::Open || tt == TagType::SelfClose {
            elements += 1;
        }
    }
    elements
}

#[inline]
fn normalize_eols_into(raw: &[u8], out: &mut String) {
    out.clear();
    let mut i = 0;
    while i < raw.len() {
        let b = raw[i];
        if b == b'\r' {
            out.push('\n');
            if i + 1 < raw.len() && raw[i + 1] == b'\n' {
                i += 2;
                continue;
            }
        } else {
            // Find next \r or end of slice and append valid UTF-8 chunk
            let start = i;
            let next_cr = memchr::memchr(b'\r', &raw[start..]).map_or(raw.len(), |off| start + off);
            if let Ok(s) = std::str::from_utf8(&raw[start..next_cr]) {
                out.push_str(s);
            } else {
                out.push_str(&String::from_utf8_lossy(&raw[start..next_cr]));
            }
            i = next_cr;
            continue;
        }
        i += 1;
    }
}

fn eval_q1(index: &XmlIndex<'_>, xpath: &CompiledXPath) -> Result<u64, String> {
    let nodes = xpath
        .eval(index)
        .map_err(|e| format!("simdxml Q1 eval error: {e}"))?;
    Ok(nodes.len() as u64)
}

fn eval_q2(index: &XmlIndex<'_>, xpath: &CompiledXPath) -> Result<u64, String> {
    let nodes = xpath
        .eval(index)
        .map_err(|e| format!("simdxml Q2 eval error: {e}"))?;
    Ok(nodes.len() as u64)
}

fn eval_q3(index: &XmlIndex<'_>, raw_input: &[u8], xpath: &CompiledXPath) -> Result<Q3Result, String> {
    let nodes = xpath
        .eval(index)
        .map_err(|e| format!("simdxml Q3 eval error: {e}"))?;

    let mut abstract_count: u64 = 0;
    let mut hasher = Fnv1aHasher::new();
    let text_ranges = &index.text_ranges;
    let mut text_cursor: usize = 0;
    let mut last_hashed_end: u64 = 0;
    let mut norm_buf = String::new();

    for node in nodes {
        let XPathNode::Element(idx) = node else {
            continue;
        };
        abstract_count += 1;
        if index.tag_type(idx) == TagType::SelfClose {
            continue;
        }
        let Some(close_idx) = index.matching_close(idx) else {
            continue;
        };
        let tag_start = index.tag_starts[idx];
        let tag_end = index.tag_starts[close_idx];

        // Guard against double-hashing if <AbstractText> were ever nested.
        if tag_end <= last_hashed_end {
            continue;
        }

        if text_cursor < text_ranges.len() && text_ranges[text_cursor].start < tag_start {
            let advance = text_ranges[text_cursor..].partition_point(|r| r.start < tag_start);
            text_cursor += advance;
        }

        while text_cursor < text_ranges.len() {
            let range = &text_ranges[text_cursor];
            if range.start >= tag_end {
                break;
            }
            if range.end <= tag_end {
                let start = range.start as usize;
                let end = range.end as usize;
                let raw = &raw_input[start..end];
                if memchr::memchr2(b'&', b'\r', raw).is_none() {
                    hasher.update_raw(raw);
                } else {
                    let is_cdata = start >= 9 && &raw_input[start - 9..start] == b"<![CDATA[";
                    if is_cdata {
                        hasher.update_eol_normalized(raw);
                    } else if memchr::memchr(b'\r', raw).is_none() {
                        let s = index.text_content(range);
                        let decoded = XmlIndex::decode_entities(s);
                        hasher.update_raw(decoded.as_bytes());
                    } else {
                        normalize_eols_into(raw, &mut norm_buf);
                        let decoded = XmlIndex::decode_entities(&norm_buf);
                        hasher.update_raw(decoded.as_bytes());
                    }
                }
            }
            text_cursor += 1;
        }

        last_hashed_end = tag_end;
    }

    Ok(Q3Result {
        abstract_count,
        text_bytes: hasher.byte_count(),
        fnv1a: hasher.hash(),
    })
}

fn emit_three_phases(
    args: &CliArgs,
    engine_label: &str,
    workload: &str,
    file_bytes: usize,
    parse_ms: &[f64],
    query_ms: &[f64],
    total_ms: &[f64],
    verify: &VerifyPayload,
) {
    let rss = peak_rss_kb();
    for (phase, samples) in [
        ("parse", parse_ms),
        ("query", query_ms),
        ("total", total_ms),
    ] {
        let stats = compute_stats(samples, file_bytes);
        emit_json_line(&JsonReport {
            engine: engine_label,
            runtime: &args.runtime,
            tier: args.tier,
            workload,
            phase,
            threads: 1,
            file_bytes,
            warmup: args.warmup,
            iters: args.iters,
            stats,
            peak_rss_kb: rss,
            doctype_prolog_skipped: false,
            verify,
        });
    }
}

fn bench_tier2_variant(
    args: &CliArgs,
    buf: &[u8],
    engine_label: &str,
    use_lazy: bool,
    workload: &str,
    q1_xpath: &CompiledXPath,
    q2_xpath: &CompiledXPath,
    q3_xpath: &CompiledXPath,
) -> Result<(), String> {
    let xpath_str = match workload {
        "q1" => Q1_XPATH,
        "q2" => Q2_XPATH,
        "q3" => Q3_XPATH,
        _ => unreachable!(),
    };

    let parse_once = || -> Result<XmlIndex<'_>, String> {
        if use_lazy {
            simdxml::parse_for_xpath(buf, xpath_str)
                .map_err(|e| format!("simdxml parse_for_xpath error: {e}"))
        } else {
            simdxml::parse(buf).map_err(|e| format!("simdxml parse error: {e}"))
        }
    };

    for _ in 0..args.warmup {
        let index = parse_once()?;
        match workload {
            "q1" => {
                black_box(eval_q1(&index, q1_xpath)?);
            }
            "q2" => {
                black_box(eval_q2(&index, q2_xpath)?);
            }
            "q3" => {
                black_box(eval_q3(&index, buf, q3_xpath)?);
            }
            _ => unreachable!(),
        }
        drop(index);
    }

    let mut parse_ms = Vec::with_capacity(args.iters);
    let mut query_ms = Vec::with_capacity(args.iters);
    let mut total_ms = Vec::with_capacity(args.iters);
    let mut verify = VerifyPayload::default();

    for _ in 0..args.iters {
        let t0 = Instant::now();
        let index = parse_once()?;
        let t1 = Instant::now();
        match workload {
            "q1" => {
                let c = black_box(eval_q1(&index, q1_xpath)?);
                let t2 = Instant::now();
                let p = (t1 - t0).as_secs_f64() * 1000.0;
                let q = (t2 - t1).as_secs_f64() * 1000.0;
                parse_ms.push(p);
                query_ms.push(q);
                total_ms.push(p + q);
                verify = VerifyPayload::from_q1(c);
            }
            "q2" => {
                let c = black_box(eval_q2(&index, q2_xpath)?);
                let t2 = Instant::now();
                let p = (t1 - t0).as_secs_f64() * 1000.0;
                let q = (t2 - t1).as_secs_f64() * 1000.0;
                parse_ms.push(p);
                query_ms.push(q);
                total_ms.push(p + q);
                verify = VerifyPayload::from_q2(c);
            }
            "q3" => {
                let r = black_box(eval_q3(&index, buf, q3_xpath)?);
                let t2 = Instant::now();
                let p = (t1 - t0).as_secs_f64() * 1000.0;
                let q = (t2 - t1).as_secs_f64() * 1000.0;
                parse_ms.push(p);
                query_ms.push(q);
                total_ms.push(p + q);
                verify = VerifyPayload::from_q3(r);
            }
            _ => unreachable!(),
        }
        drop(index);
    }

    emit_three_phases(
        args,
        engine_label,
        workload,
        buf.len(),
        &parse_ms,
        &query_ms,
        &total_ms,
        &verify,
    );
    Ok(())
}

fn bench_scan(
    args: &CliArgs,
    buf: &[u8],
    engine_label: &str,
    threads: usize,
    indexed: bool,
) -> Result<(), String> {
    let parse_once = || -> Result<XmlIndex<'_>, String> {
        if args.tier == 1 {
            simdxml::parse(buf).map_err(|e| format!("simdxml parse error: {e}"))
        } else if indexed {
            simdxml::parallel::parse_parallel_indexed(buf, threads)
                .map_err(|e| format!("simdxml parse_parallel_indexed error: {e}"))
        } else {
            simdxml::parallel::parse_parallel(buf, threads)
                .map_err(|e| format!("simdxml parse_parallel error: {e}"))
        }
    };

    for _ in 0..args.warmup {
        let index = parse_once()?;
        black_box(index.tag_count());
        drop(index);
    }

    let mut samples = Vec::with_capacity(args.iters);
    let mut verify = VerifyPayload::default();

    for i in 0..args.iters {
        let t0 = Instant::now();
        let index = parse_once()?;
        let elapsed_ms = t0.elapsed().as_secs_f64() * 1000.0;
        black_box(index.tag_count());
        samples.push(elapsed_ms);

        // Compute verification counts outside the timed section on the last iteration.
        if i + 1 == args.iters {
            verify = VerifyPayload {
                element_count: Some(count_elements_in_index(&index)),
                tag_count: Some(index.tag_count() as u64),
                text_node_count: Some(index.text_count() as u64),
                text_bytes_mode: Some("raw"),
                ..VerifyPayload::default()
            };
        }
        drop(index);
    }

    let stats = compute_stats(&samples, buf.len());
    emit_json_line(&JsonReport {
        engine: engine_label,
        runtime: &args.runtime,
        tier: args.tier,
        workload: "scan",
        phase: "total",
        threads,
        file_bytes: buf.len(),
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
    let args = match CliArgs::parse("simdxml") {
        Ok(a) => a,
        Err(msg) => {
            eprintln!("{msg}");
            process::exit(2);
        }
    };

    if !matches!(
        args.engine.as_str(),
        "simdxml" | "simdxml-full" | "simdxml-lazy" | "simdxml-indexed"
    ) {
        eprintln!(
            "simdxml_bench supports --engine simdxml|simdxml-full|simdxml-lazy|simdxml-indexed (got {})",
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

    let result = match args.tier {
        1 => {
            if args.workload != "scan" && args.workload != "all" {
                Err(format!(
                    "tier 1 only supports --workload scan (got {})",
                    args.workload
                ))
            } else {
                bench_scan(&args, &buf, "simdxml", 1, false)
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

            let q1_xpath = CompiledXPath::compile(Q1_XPATH).expect("valid Q1 xpath");
            let q2_xpath = CompiledXPath::compile(Q2_XPATH).expect("valid Q2 xpath");
            let q3_xpath = CompiledXPath::compile(Q3_XPATH).expect("valid Q3 xpath");

            let run_full = args.engine == "simdxml" || args.engine == "simdxml-full";
            let run_lazy = args.engine == "simdxml" || args.engine == "simdxml-lazy";

            let mut res = Ok(());
            if run_full {
                for &w in workloads {
                    res = bench_tier2_variant(
                        &args, &buf, "simdxml", false, w, &q1_xpath, &q2_xpath, &q3_xpath,
                    );
                    if res.is_err() {
                        break;
                    }
                }
            }
            if res.is_ok() && run_lazy {
                for &w in workloads {
                    res = bench_tier2_variant(
                        &args,
                        &buf,
                        "simdxml-lazy",
                        true,
                        w,
                        &q1_xpath,
                        &q2_xpath,
                        &q3_xpath,
                    );
                    if res.is_err() {
                        break;
                    }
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
            } else if args.engine == "simdxml-indexed" {
                bench_scan(&args, &buf, "simdxml-indexed", args.threads, true)
            } else {
                bench_scan(&args, &buf, "simdxml", args.threads, false)
            }
        }
        _ => unreachable!(),
    };

    if let Err(e) = result {
        eprintln!("{e}");
        process::exit(1);
    }
}
