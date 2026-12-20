#include "bench_common.h"
#include "pugixml.hpp"

#include <cstring>
#include <vector>

#if defined(__GNUC__) && !defined(__clang__)
#define PUGIXML_DEFAULT_RUNTIME \
    "cpp-g++-" BENCH_STR(__GNUC__) "." BENCH_STR(__GNUC_MINOR__) "." BENCH_STR(__GNUC_PATCHLEVEL__)
#elif defined(__clang__)
#define PUGIXML_DEFAULT_RUNTIME \
    "cpp-clang++-" BENCH_STR(__clang_major__) "." BENCH_STR(__clang_minor__) "." BENCH_STR(__clang_patchlevel__)
#else
#define PUGIXML_DEFAULT_RUNTIME "cpp-native"
#endif

// Preserve CDATA, entity unescaping, XML 1.0 EOL normalization, attribute normalization,
// and whitespace-only PCDATA (required for mixed content like <i>foo</i> <i>bar</i>).
static constexpr unsigned int PUGI_PARSE_FLAGS = pugi::parse_default | pugi::parse_ws_pcdata;

struct Q3Result {
    uint64_t abstract_count = 0;
    uint64_t text_bytes = 0;
    uint64_t fnv1a = BENCH_FNV1A_OFFSET;
};

struct Tier1Result {
    uint64_t element_count = 0;
    uint64_t attribute_count = 0;
    uint64_t text_node_count = 0;
    uint64_t total_text_bytes = 0;
    uint64_t non_ws_text_node_count = 0;
    uint64_t non_ws_text_bytes = 0;
};

static Tier1Result eval_dom_tier1(const pugi::xml_document &doc) {
    Tier1Result out{};
    pugi::xml_node root = doc.document_element();
    if (!root) {
        return out;
    }

    pugi::xml_node cur = root;
    while (cur) {
        pugi::xml_node_type t = cur.type();
        if (t == pugi::node_element) {
            out.element_count++;
            for (pugi::xml_attribute attr = cur.first_attribute(); attr; attr = attr.next_attribute()) {
                out.attribute_count++;
            }
        } else if (t == pugi::node_pcdata || t == pugi::node_cdata) {
            const char *val = cur.value();
            if (val != nullptr && val[0] != '\0') {
                size_t len = 0;
                int non_ws = 0;
                const auto *p = reinterpret_cast<const unsigned char *>(val);
                while (p[len] != '\0') {
                    unsigned char c = p[len];
                    if (c != ' ' && c != '\t' && c != '\r' && c != '\n') {
                        non_ws = 1;
                    }
                    len++;
                }
                out.text_node_count++;
                out.total_text_bytes += static_cast<uint64_t>(len);
                if (non_ws) {
                    out.non_ws_text_node_count++;
                    out.non_ws_text_bytes += static_cast<uint64_t>(len);
                }
            }
        }

        if (t == pugi::node_element && cur.first_child()) {
            cur = cur.first_child();
            continue;
        }
        while (cur) {
            if (cur == root) {
                cur = pugi::xml_node();
                break;
            }
            if (cur.next_sibling()) {
                cur = cur.next_sibling();
                break;
            }
            cur = cur.parent();
        }
    }
    return out;
}

static uint64_t eval_dom_q1(const pugi::xml_document &doc) {
    uint64_t count = 0;
    pugi::xml_node root = doc.document_element();
    pugi::xml_node cur = root;
    while (cur) {
        pugi::xml_node_type t = cur.type();
        if (t == pugi::node_element) {
            const char *name = cur.name();
            if (name[0] == 'M' && std::strcmp(name, "MeshHeading") == 0) {
                count++;
            }
            if (cur.first_child()) {
                cur = cur.first_child();
                continue;
            }
        }
        while (cur) {
            if (cur == root) {
                cur = pugi::xml_node();
                break;
            }
            if (cur.next_sibling()) {
                cur = cur.next_sibling();
                break;
            }
            cur = cur.parent();
        }
    }
    return count;
}

static uint64_t eval_dom_q2(const pugi::xml_document &doc) {
    uint64_t count = 0;
    pugi::xml_node root = doc.document_element();
    pugi::xml_node cur = root;
    while (cur) {
        pugi::xml_node_type t = cur.type();
        if (t == pugi::node_element) {
            const char *name = cur.name();
            if (name[0] == 'D' && std::strcmp(name, "DescriptorName") == 0) {
                pugi::xml_attribute attr = cur.attribute("MajorTopicYN");
                if (attr) {
                    const char *val = attr.value();
                    if (val[0] == 'Y' && val[1] == '\0') {
                        count++;
                    }
                }
            }
            if (cur.first_child()) {
                cur = cur.first_child();
                continue;
            }
        }
        while (cur) {
            if (cur == root) {
                cur = pugi::xml_node();
                break;
            }
            if (cur.next_sibling()) {
                cur = cur.next_sibling();
                break;
            }
            cur = cur.parent();
        }
    }
    return count;
}

static Q3Result eval_dom_q3(const pugi::xml_document &doc) {
    Q3Result out{};
    pugi::xml_node root = doc.document_element();
    pugi::xml_node cur = root;
    int in_abstract = 0;

    while (cur) {
        pugi::xml_node_type t = cur.type();
        if (t == pugi::node_element) {
            const char *name = cur.name();
            if (name[0] == 'A' && std::strcmp(name, "AbstractText") == 0) {
                out.abstract_count++;
                in_abstract++;
            }
            if (cur.first_child()) {
                cur = cur.first_child();
                continue;
            }
        } else if (in_abstract > 0 && (t == pugi::node_pcdata || t == pugi::node_cdata)) {
            bench_fnv1a_update_cstr(&out.fnv1a, &out.text_bytes, cur.value());
        }

        while (cur) {
            if (cur.type() == pugi::node_element) {
                const char *name = cur.name();
                if (name[0] == 'A' && std::strcmp(name, "AbstractText") == 0) {
                    in_abstract--;
                }
            }
            if (cur == root) {
                cur = pugi::xml_node();
                break;
            }
            if (cur.next_sibling()) {
                cur = cur.next_sibling();
                break;
            }
            cur = cur.parent();
        }
    }
    return out;
}

static void hash_descendant_text_of_node(pugi::xml_node elem, uint64_t *hash, uint64_t *text_bytes) {
    pugi::xml_node cur = elem.first_child();
    while (cur) {
        pugi::xml_node_type t = cur.type();
        if (t == pugi::node_pcdata || t == pugi::node_cdata) {
            bench_fnv1a_update_cstr(hash, text_bytes, cur.value());
        }
        if (t == pugi::node_element && cur.first_child()) {
            cur = cur.first_child();
            continue;
        }
        while (cur) {
            if (cur == elem) {
                cur = pugi::xml_node();
                break;
            }
            if (cur.next_sibling()) {
                cur = cur.next_sibling();
                break;
            }
            cur = cur.parent();
        }
    }
}

static Q3Result eval_xpath_q3(const pugi::xml_document &doc, const pugi::xpath_query &xp) {
    Q3Result out{};
    pugi::xpath_node_set nodes = xp.evaluate_node_set(doc);
    out.abstract_count = static_cast<uint64_t>(nodes.size());
    for (const pugi::xpath_node &xn : nodes) {
        pugi::xml_node node = xn.node();
        if (node) {
            hash_descendant_text_of_node(node, &out.fnv1a, &out.text_bytes);
        }
    }
    return out;
}

enum class PugiMode {
    CopyDom,
    InplaceDom,
    CopyXPath
};

static int bench_tier2_mode(
    const BenchArgs &args,
    const unsigned char *buf,
    size_t file_bytes,
    const char *engine_label,
    PugiMode mode,
    const char *workload
) {
    std::vector<char> scratch;
    if (mode == PugiMode::InplaceDom) {
        scratch.resize(file_bytes > 0 ? file_bytes : 1);
    }

    pugi::xpath_query q1_xp("//MeshHeading");
    pugi::xpath_query q2_xp("//DescriptorName[@MajorTopicYN='Y']");
    pugi::xpath_query q3_xp("//AbstractText");

    std::vector<double> parse_ms(static_cast<size_t>(args.iters));
    std::vector<double> query_ms(static_cast<size_t>(args.iters));
    std::vector<double> total_ms(static_cast<size_t>(args.iters));

    BenchVerify verify{};
    std::memset(&verify, 0, sizeof(verify));

    auto run_iter = [&](bool record, int idx) -> int {
        if (mode == PugiMode::InplaceDom && file_bytes > 0) {
            std::memcpy(scratch.data(), buf, file_bytes);
        }

        pugi::xml_document doc;
        double t0 = bench_now_ms();
        pugi::xml_parse_result pres = (mode == PugiMode::InplaceDom)
            ? doc.load_buffer_inplace(scratch.data(), file_bytes, PUGI_PARSE_FLAGS)
            : doc.load_buffer(buf, file_bytes, PUGI_PARSE_FLAGS);
        double t1 = bench_now_ms();

        if (!pres) {
            fprintf(stderr, "pugixml parse error at offset %td: %s\n", pres.offset, pres.description());
            return -1;
        }

        if (std::strcmp(workload, "q1") == 0) {
            uint64_t c = (mode == PugiMode::CopyXPath)
                ? static_cast<uint64_t>(q1_xp.evaluate_node_set(doc).size())
                : eval_dom_q1(doc);
            double t2 = bench_now_ms();
            bench_do_not_optimize_u64(c);
            if (record) {
                parse_ms[static_cast<size_t>(idx)] = t1 - t0;
                query_ms[static_cast<size_t>(idx)] = t2 - t1;
                total_ms[static_cast<size_t>(idx)] = (t1 - t0) + (t2 - t1);
                verify.has_q1_mesh_heading_count = 1;
                verify.q1_mesh_heading_count = c;
            }
        } else if (std::strcmp(workload, "q2") == 0) {
            uint64_t c = (mode == PugiMode::CopyXPath)
                ? static_cast<uint64_t>(q2_xp.evaluate_node_set(doc).size())
                : eval_dom_q2(doc);
            double t2 = bench_now_ms();
            bench_do_not_optimize_u64(c);
            if (record) {
                parse_ms[static_cast<size_t>(idx)] = t1 - t0;
                query_ms[static_cast<size_t>(idx)] = t2 - t1;
                total_ms[static_cast<size_t>(idx)] = (t1 - t0) + (t2 - t1);
                verify.has_q2_major_descriptor_count = 1;
                verify.q2_major_descriptor_count = c;
            }
        } else {
            Q3Result r = (mode == PugiMode::CopyXPath)
                ? eval_xpath_q3(doc, q3_xp)
                : eval_dom_q3(doc);
            double t2 = bench_now_ms();
            bench_do_not_optimize_u64(r.fnv1a);
            if (record) {
                parse_ms[static_cast<size_t>(idx)] = t1 - t0;
                query_ms[static_cast<size_t>(idx)] = t2 - t1;
                total_ms[static_cast<size_t>(idx)] = (t1 - t0) + (t2 - t1);
                verify.has_q3 = 1;
                verify.q3_abstract_count = r.abstract_count;
                verify.q3_text_bytes = r.text_bytes;
                verify.q3_fnv1a = r.fnv1a;
            }
        }
        return 0;
    };

    for (int i = 0; i < args.warmup; i++) {
        if (run_iter(false, 0) != 0) {
            return -1;
        }
    }
    for (int i = 0; i < args.iters; i++) {
        if (run_iter(true, i) != 0) {
            return -1;
        }
    }

    uint64_t rss = bench_peak_rss_kb();
    BenchStats st_parse = bench_compute_stats(parse_ms.data(), args.iters, file_bytes);
    BenchStats st_query = bench_compute_stats(query_ms.data(), args.iters, file_bytes);
    BenchStats st_total = bench_compute_stats(total_ms.data(), args.iters, file_bytes);

    bench_emit_json_line(engine_label, args.runtime, args.tier, workload, "parse", 1, file_bytes, args.warmup, args.iters, &st_parse, rss, &verify);
    bench_emit_json_line(engine_label, args.runtime, args.tier, workload, "query", 1, file_bytes, args.warmup, args.iters, &st_query, rss, &verify);
    bench_emit_json_line(engine_label, args.runtime, args.tier, workload, "total", 1, file_bytes, args.warmup, args.iters, &st_total, rss, &verify);
    return 0;
}

int main(int argc, char **argv) {
    BenchArgs args{};
    if (bench_parse_cli(argc, argv, "pugixml", PUGIXML_DEFAULT_RUNTIME, &args) != 0) {
        return 2;
    }

    bool is_default = std::strcmp(args.engine, "pugixml") == 0;
    bool is_copy = std::strcmp(args.engine, "pugixml-copy") == 0;
    bool is_inplace = std::strcmp(args.engine, "pugixml-inplace") == 0;
    bool is_xpath = std::strcmp(args.engine, "pugixml-xpath") == 0;
    if (!is_default && !is_copy && !is_inplace && !is_xpath) {
        fprintf(stderr,
            "pugixml_bench supports --engine pugixml|pugixml-copy|pugixml-inplace|pugixml-xpath (got %s)\n",
            args.engine);
        return 2;
    }

    size_t file_bytes = 0;
    unsigned char *buf = bench_load_file(args.file_path, &file_bytes);
    if (!buf) {
        return 1;
    }

    int rc = 0;

    if (args.tier == 1) {
        if (std::strcmp(args.workload, "scan") != 0 && std::strcmp(args.workload, "all") != 0) {
            fprintf(stderr, "tier 1 only supports --workload scan (got %s)\n", args.workload);
            rc = 2;
        } else {
            std::vector<double> samples(static_cast<size_t>(args.iters));
            Tier1Result last{};
            for (int i = 0; i < args.warmup && rc == 0; i++) {
                pugi::xml_document doc;
                pugi::xml_parse_result pres = doc.load_buffer(buf, file_bytes, PUGI_PARSE_FLAGS);
                if (!pres) {
                    fprintf(stderr, "pugixml parse error at offset %td: %s\n", pres.offset, pres.description());
                    rc = 1;
                    break;
                }
                bench_do_not_optimize_u64(eval_dom_tier1(doc).total_text_bytes);
            }
            for (int i = 0; i < args.iters && rc == 0; i++) {
                pugi::xml_document doc;
                double t0 = bench_now_ms();
                pugi::xml_parse_result pres = doc.load_buffer(buf, file_bytes, PUGI_PARSE_FLAGS);
                if (!pres) {
                    fprintf(stderr, "pugixml parse error at offset %td: %s\n", pres.offset, pres.description());
                    rc = 1;
                    break;
                }
                last = eval_dom_tier1(doc);
                double t1 = bench_now_ms();
                samples[static_cast<size_t>(i)] = t1 - t0;
                bench_do_not_optimize_u64(last.total_text_bytes);
            }
            if (rc == 0) {
                BenchVerify verify{};
                std::memset(&verify, 0, sizeof(verify));
                verify.has_element_count = 1;
                verify.element_count = last.element_count;
                verify.has_attribute_count = 1;
                verify.attribute_count = last.attribute_count;
                verify.has_text_node_count = 1;
                verify.text_node_count = last.text_node_count;
                verify.has_total_text_bytes = 1;
                verify.total_text_bytes = last.total_text_bytes;
                verify.has_non_ws_text_node_count = 1;
                verify.non_ws_text_node_count = last.non_ws_text_node_count;
                verify.has_non_ws_text_bytes = 1;
                verify.non_ws_text_bytes = last.non_ws_text_bytes;
                verify.text_bytes_mode = "decoded";

                BenchStats stats = bench_compute_stats(samples.data(), args.iters, file_bytes);
                bench_emit_json_line(
                    "pugixml",
                    args.runtime,
                    args.tier,
                    "scan",
                    "total",
                    1,
                    file_bytes,
                    args.warmup,
                    args.iters,
                    &stats,
                    bench_peak_rss_kb(),
                    &verify
                );
            }
        }
    } else if (args.tier == 2) {
        const char *workloads[3];
        int num_workloads = 0;
        if (std::strcmp(args.workload, "all") == 0) {
            workloads[0] = "q1";
            workloads[1] = "q2";
            workloads[2] = "q3";
            num_workloads = 3;
        } else if (std::strcmp(args.workload, "q1") == 0 ||
                   std::strcmp(args.workload, "q2") == 0 ||
                   std::strcmp(args.workload, "q3") == 0) {
            workloads[0] = args.workload;
            num_workloads = 1;
        } else {
            fprintf(stderr, "tier 2 does not support --workload %s\n", args.workload);
            rc = 2;
        }

        if (rc == 0 && (is_default || is_copy)) {
            for (int w = 0; w < num_workloads && rc == 0; w++) {
                if (bench_tier2_mode(args, buf, file_bytes, "pugixml", PugiMode::CopyDom, workloads[w]) != 0) {
                    rc = 1;
                }
            }
        }
        if (rc == 0 && (is_default || is_inplace)) {
            for (int w = 0; w < num_workloads && rc == 0; w++) {
                if (bench_tier2_mode(args, buf, file_bytes, "pugixml-inplace", PugiMode::InplaceDom, workloads[w]) != 0) {
                    rc = 1;
                }
            }
        }
        if (rc == 0 && is_xpath) {
            for (int w = 0; w < num_workloads && rc == 0; w++) {
                if (bench_tier2_mode(args, buf, file_bytes, "pugixml-xpath", PugiMode::CopyXPath, workloads[w]) != 0) {
                    rc = 1;
                }
            }
        }
    } else {
        fprintf(stderr, "pugixml_bench supports --tier 1 and --tier 2 (got %d)\n", args.tier);
        rc = 2;
    }

    free(buf);
    return rc;
}
