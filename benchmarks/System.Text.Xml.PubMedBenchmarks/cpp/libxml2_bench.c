#define _POSIX_C_SOURCE 200809L

#include "bench_common.h"

#include <limits.h>
#include <libxml/parser.h>
#include <libxml/tree.h>
#include <libxml/xmlreader.h>

#if defined(__GNUC__) && !defined(__clang__)
#define LIBXML2_DEFAULT_RUNTIME \
    "c-gcc-" BENCH_STR(__GNUC__) "." BENCH_STR(__GNUC_MINOR__) "." BENCH_STR(__GNUC_PATCHLEVEL__)
#elif defined(__clang__)
#define LIBXML2_DEFAULT_RUNTIME \
    "c-clang-" BENCH_STR(__clang_major__) "." BENCH_STR(__clang_minor__) "." BENCH_STR(__clang_patchlevel__)
#else
#define LIBXML2_DEFAULT_RUNTIME "c-native"
#endif

static const int LIBXML2_PARSE_OPTS = XML_PARSE_HUGE | XML_PARSE_NONET | XML_PARSE_COMPACT;

typedef struct {
    uint64_t element_count;
    uint64_t attribute_count;
    uint64_t text_node_count;
    uint64_t total_text_bytes;
    uint64_t non_ws_text_node_count;
    uint64_t non_ws_text_bytes;
} Tier1Result;

typedef struct {
    uint64_t abstract_count;
    uint64_t text_bytes;
    uint64_t fnv1a;
} Q3Result;

static int run_reader_tier1(const unsigned char *buf, int len, Tier1Result *out) {
    memset(out, 0, sizeof(*out));
    xmlTextReaderPtr reader = xmlReaderForMemory((const char *)buf, len, NULL, NULL, LIBXML2_PARSE_OPTS);
    if (!reader) {
        fprintf(stderr, "libxml2: xmlReaderForMemory failed\n");
        return -1;
    }

    int open_depth = 0;
    int ret;
    while ((ret = xmlTextReaderRead(reader)) == 1) {
        int ntype = xmlTextReaderNodeType(reader);
        if (ntype == XML_READER_TYPE_ELEMENT) {
            int is_empty = xmlTextReaderIsEmptyElement(reader);
            out->element_count++;
            if (xmlTextReaderHasAttributes(reader) == 1) {
                while (xmlTextReaderMoveToNextAttribute(reader) == 1) {
                    out->attribute_count++;
                }
                xmlTextReaderMoveToElement(reader);
            }
            if (!is_empty) {
                open_depth++;
            }
        } else if (ntype == XML_READER_TYPE_END_ELEMENT) {
            if (open_depth > 0) {
                open_depth--;
            }
        } else if (open_depth >= 1 &&
                   (ntype == XML_READER_TYPE_TEXT ||
                    ntype == XML_READER_TYPE_CDATA ||
                    ntype == XML_READER_TYPE_WHITESPACE ||
                    ntype == XML_READER_TYPE_SIGNIFICANT_WHITESPACE)) {
            const xmlChar *val = xmlTextReaderConstValue(reader);
            if (val != NULL && val[0] != '\0') {
                size_t slen = 0;
                int non_ws = 0;
                const unsigned char *p = (const unsigned char *)val;
                while (p[slen] != '\0') {
                    unsigned char c = p[slen];
                    if (c != ' ' && c != '\t' && c != '\r' && c != '\n') {
                        non_ws = 1;
                    }
                    slen++;
                }
                out->text_node_count++;
                out->total_text_bytes += (uint64_t)slen;
                if (non_ws) {
                    out->non_ws_text_node_count++;
                    out->non_ws_text_bytes += (uint64_t)slen;
                }
            }
        }
    }

    xmlFreeTextReader(reader);
    if (ret != 0) {
        fprintf(stderr, "libxml2: xmlTextReaderRead failed (ret=%d)\n", ret);
        return -1;
    }
    return 0;
}

static int run_reader_q1(const unsigned char *buf, int len, uint64_t *out_count) {
    uint64_t count = 0;
    xmlTextReaderPtr reader = xmlReaderForMemory((const char *)buf, len, NULL, NULL, LIBXML2_PARSE_OPTS);
    if (!reader) {
        fprintf(stderr, "libxml2: xmlReaderForMemory failed\n");
        return -1;
    }

    int ret;
    while ((ret = xmlTextReaderRead(reader)) == 1) {
        if (xmlTextReaderNodeType(reader) == XML_READER_TYPE_ELEMENT) {
            const xmlChar *name = xmlTextReaderConstName(reader);
            if (name != NULL && name[0] == 'M' && strcmp((const char *)name, "MeshHeading") == 0) {
                count++;
            }
        }
    }

    xmlFreeTextReader(reader);
    if (ret != 0) {
        fprintf(stderr, "libxml2: reader Q1 failed (ret=%d)\n", ret);
        return -1;
    }
    *out_count = count;
    return 0;
}

static int run_reader_q2(const unsigned char *buf, int len, uint64_t *out_count) {
    uint64_t count = 0;
    xmlTextReaderPtr reader = xmlReaderForMemory((const char *)buf, len, NULL, NULL, LIBXML2_PARSE_OPTS);
    if (!reader) {
        fprintf(stderr, "libxml2: xmlReaderForMemory failed\n");
        return -1;
    }

    int ret;
    while ((ret = xmlTextReaderRead(reader)) == 1) {
        if (xmlTextReaderNodeType(reader) == XML_READER_TYPE_ELEMENT) {
            const xmlChar *name = xmlTextReaderConstName(reader);
            if (name != NULL && name[0] == 'D' && strcmp((const char *)name, "DescriptorName") == 0) {
                if (xmlTextReaderHasAttributes(reader) == 1) {
                    while (xmlTextReaderMoveToNextAttribute(reader) == 1) {
                        const xmlChar *aname = xmlTextReaderConstName(reader);
                        if (aname != NULL && aname[0] == 'M' &&
                            strcmp((const char *)aname, "MajorTopicYN") == 0) {
                            const xmlChar *aval = xmlTextReaderConstValue(reader);
                            if (aval != NULL && aval[0] == 'Y' && aval[1] == '\0') {
                                count++;
                            }
                            break;
                        }
                    }
                    xmlTextReaderMoveToElement(reader);
                }
            }
        }
    }

    xmlFreeTextReader(reader);
    if (ret != 0) {
        fprintf(stderr, "libxml2: reader Q2 failed (ret=%d)\n", ret);
        return -1;
    }
    *out_count = count;
    return 0;
}

static int run_reader_q3(const unsigned char *buf, int len, Q3Result *out) {
    uint64_t abstract_count = 0;
    uint64_t hash = BENCH_FNV1A_OFFSET;
    uint64_t text_bytes = 0;
    int in_abstract_depth = 0;

    xmlTextReaderPtr reader = xmlReaderForMemory((const char *)buf, len, NULL, NULL, LIBXML2_PARSE_OPTS);
    if (!reader) {
        fprintf(stderr, "libxml2: xmlReaderForMemory failed\n");
        return -1;
    }

    int ret;
    while ((ret = xmlTextReaderRead(reader)) == 1) {
        int ntype = xmlTextReaderNodeType(reader);
        if (ntype == XML_READER_TYPE_ELEMENT) {
            const xmlChar *name = xmlTextReaderConstName(reader);
            if (name != NULL && name[0] == 'A' && strcmp((const char *)name, "AbstractText") == 0) {
                abstract_count++;
                if (!xmlTextReaderIsEmptyElement(reader)) {
                    in_abstract_depth++;
                }
            }
        } else if (ntype == XML_READER_TYPE_END_ELEMENT) {
            if (in_abstract_depth > 0) {
                const xmlChar *name = xmlTextReaderConstName(reader);
                if (name != NULL && name[0] == 'A' && strcmp((const char *)name, "AbstractText") == 0) {
                    in_abstract_depth--;
                }
            }
        } else if (in_abstract_depth > 0 &&
                   (ntype == XML_READER_TYPE_TEXT ||
                    ntype == XML_READER_TYPE_CDATA ||
                    ntype == XML_READER_TYPE_WHITESPACE ||
                    ntype == XML_READER_TYPE_SIGNIFICANT_WHITESPACE)) {
            const xmlChar *val = xmlTextReaderConstValue(reader);
            if (val != NULL) {
                bench_fnv1a_update_cstr(&hash, &text_bytes, (const char *)val);
            }
        }
    }

    xmlFreeTextReader(reader);
    if (ret != 0) {
        fprintf(stderr, "libxml2: reader Q3 failed (ret=%d)\n", ret);
        return -1;
    }
    out->abstract_count = abstract_count;
    out->text_bytes = text_bytes;
    out->fnv1a = hash;
    return 0;
}

static uint64_t eval_dom_q1(xmlDocPtr doc) {
    uint64_t count = 0;
    xmlNodePtr root = xmlDocGetRootElement(doc);
    xmlNodePtr cur = root;
    while (cur != NULL) {
        if (cur->type == XML_ELEMENT_NODE &&
            cur->name != NULL &&
            cur->name[0] == 'M' &&
            strcmp((const char *)cur->name, "MeshHeading") == 0) {
            count++;
        }
        if (cur->type == XML_ELEMENT_NODE && cur->children != NULL) {
            cur = cur->children;
            continue;
        }
        while (cur != NULL) {
            if (cur == root) {
                cur = NULL;
                break;
            }
            if (cur->next != NULL) {
                cur = cur->next;
                break;
            }
            cur = cur->parent;
        }
    }
    return count;
}

static uint64_t eval_dom_q2(xmlDocPtr doc) {
    uint64_t count = 0;
    xmlNodePtr root = xmlDocGetRootElement(doc);
    xmlNodePtr cur = root;
    while (cur != NULL) {
        if (cur->type == XML_ELEMENT_NODE &&
            cur->name != NULL &&
            cur->name[0] == 'D' &&
            strcmp((const char *)cur->name, "DescriptorName") == 0) {
            for (xmlAttrPtr attr = cur->properties; attr != NULL; attr = attr->next) {
                if (attr->name != NULL &&
                    attr->name[0] == 'M' &&
                    strcmp((const char *)attr->name, "MajorTopicYN") == 0) {
                    if (attr->children != NULL &&
                        attr->children->type == XML_TEXT_NODE &&
                        attr->children->next == NULL &&
                        attr->children->content != NULL) {
                        if (attr->children->content[0] == 'Y' && attr->children->content[1] == '\0') {
                            count++;
                        }
                    } else {
                        xmlChar *val = xmlNodeListGetString(doc, attr->children, 1);
                        if (val != NULL) {
                            if (val[0] == 'Y' && val[1] == '\0') {
                                count++;
                            }
                            xmlFree(val);
                        }
                    }
                    break;
                }
            }
        }
        if (cur->type == XML_ELEMENT_NODE && cur->children != NULL) {
            cur = cur->children;
            continue;
        }
        while (cur != NULL) {
            if (cur == root) {
                cur = NULL;
                break;
            }
            if (cur->next != NULL) {
                cur = cur->next;
                break;
            }
            cur = cur->parent;
        }
    }
    return count;
}

static Q3Result eval_dom_q3(xmlDocPtr doc) {
    Q3Result out;
    out.abstract_count = 0;
    out.text_bytes = 0;
    out.fnv1a = BENCH_FNV1A_OFFSET;

    xmlNodePtr root = xmlDocGetRootElement(doc);
    xmlNodePtr cur = root;
    int in_abstract = 0;

    while (cur != NULL) {
        if (cur->type == XML_ELEMENT_NODE) {
            if (cur->name != NULL &&
                cur->name[0] == 'A' &&
                strcmp((const char *)cur->name, "AbstractText") == 0) {
                out.abstract_count++;
                in_abstract++;
            }
        } else if (in_abstract > 0 &&
                   (cur->type == XML_TEXT_NODE || cur->type == XML_CDATA_SECTION_NODE)) {
            if (cur->content != NULL) {
                bench_fnv1a_update_cstr(&out.fnv1a, &out.text_bytes, (const char *)cur->content);
            }
        }

        if (cur->type == XML_ELEMENT_NODE && cur->children != NULL) {
            cur = cur->children;
            continue;
        }

        while (cur != NULL) {
            if (cur->type == XML_ELEMENT_NODE &&
                cur->name != NULL &&
                cur->name[0] == 'A' &&
                strcmp((const char *)cur->name, "AbstractText") == 0) {
                in_abstract--;
            }
            if (cur == root) {
                cur = NULL;
                break;
            }
            if (cur->next != NULL) {
                cur = cur->next;
                break;
            }
            cur = cur->parent;
        }
    }
    return out;
}

static int bench_reader_tier2_workload(
    const BenchArgs *args,
    const unsigned char *buf,
    size_t file_bytes,
    const char *workload
) {
    int len = (int)file_bytes;
    double *samples = (double *)malloc((size_t)args->iters * sizeof(double));
    if (!samples) {
        fprintf(stderr, "out of memory\n");
        return -1;
    }

    BenchVerify verify;
    memset(&verify, 0, sizeof(verify));

    for (int i = 0; i < args->warmup; i++) {
        if (strcmp(workload, "q1") == 0) {
            uint64_t c = 0;
            if (run_reader_q1(buf, len, &c) != 0) { free(samples); return -1; }
            bench_do_not_optimize_u64(c);
        } else if (strcmp(workload, "q2") == 0) {
            uint64_t c = 0;
            if (run_reader_q2(buf, len, &c) != 0) { free(samples); return -1; }
            bench_do_not_optimize_u64(c);
        } else {
            Q3Result r;
            if (run_reader_q3(buf, len, &r) != 0) { free(samples); return -1; }
            bench_do_not_optimize_u64(r.fnv1a);
        }
    }

    for (int i = 0; i < args->iters; i++) {
        double t0 = bench_now_ms();
        if (strcmp(workload, "q1") == 0) {
            uint64_t c = 0;
            if (run_reader_q1(buf, len, &c) != 0) { free(samples); return -1; }
            double t1 = bench_now_ms();
            samples[i] = t1 - t0;
            bench_do_not_optimize_u64(c);
            verify.has_q1_mesh_heading_count = 1;
            verify.q1_mesh_heading_count = c;
        } else if (strcmp(workload, "q2") == 0) {
            uint64_t c = 0;
            if (run_reader_q2(buf, len, &c) != 0) { free(samples); return -1; }
            double t1 = bench_now_ms();
            samples[i] = t1 - t0;
            bench_do_not_optimize_u64(c);
            verify.has_q2_major_descriptor_count = 1;
            verify.q2_major_descriptor_count = c;
        } else {
            Q3Result r;
            if (run_reader_q3(buf, len, &r) != 0) { free(samples); return -1; }
            double t1 = bench_now_ms();
            samples[i] = t1 - t0;
            bench_do_not_optimize_u64(r.fnv1a);
            verify.has_q3 = 1;
            verify.q3_abstract_count = r.abstract_count;
            verify.q3_text_bytes = r.text_bytes;
            verify.q3_fnv1a = r.fnv1a;
        }
    }

    BenchStats stats = bench_compute_stats(samples, args->iters, file_bytes);
    bench_emit_json_line(
        "libxml2",
        args->runtime,
        args->tier,
        workload,
        "total",
        1,
        file_bytes,
        args->warmup,
        args->iters,
        &stats,
        bench_peak_rss_kb(),
        &verify
    );
    free(samples);
    return 0;
}

static int bench_dom_tier2_workload(
    const BenchArgs *args,
    const unsigned char *buf,
    size_t file_bytes,
    const char *workload
) {
    int len = (int)file_bytes;
    double *parse_ms = (double *)malloc((size_t)args->iters * sizeof(double));
    double *query_ms = (double *)malloc((size_t)args->iters * sizeof(double));
    double *total_ms = (double *)malloc((size_t)args->iters * sizeof(double));
    if (!parse_ms || !query_ms || !total_ms) {
        fprintf(stderr, "out of memory\n");
        free(parse_ms);
        free(query_ms);
        free(total_ms);
        return -1;
    }

    BenchVerify verify;
    memset(&verify, 0, sizeof(verify));

    for (int i = 0; i < args->warmup; i++) {
        xmlDocPtr doc = xmlReadMemory((const char *)buf, len, NULL, NULL, LIBXML2_PARSE_OPTS);
        if (!doc) {
            fprintf(stderr, "libxml2: xmlReadMemory failed\n");
            free(parse_ms); free(query_ms); free(total_ms);
            return -1;
        }
        if (strcmp(workload, "q1") == 0) {
            bench_do_not_optimize_u64(eval_dom_q1(doc));
        } else if (strcmp(workload, "q2") == 0) {
            bench_do_not_optimize_u64(eval_dom_q2(doc));
        } else {
            bench_do_not_optimize_u64(eval_dom_q3(doc).fnv1a);
        }
        xmlFreeDoc(doc);
    }

    for (int i = 0; i < args->iters; i++) {
        double t0 = bench_now_ms();
        xmlDocPtr doc = xmlReadMemory((const char *)buf, len, NULL, NULL, LIBXML2_PARSE_OPTS);
        double t1 = bench_now_ms();
        if (!doc) {
            fprintf(stderr, "libxml2: xmlReadMemory failed\n");
            free(parse_ms); free(query_ms); free(total_ms);
            return -1;
        }
        if (strcmp(workload, "q1") == 0) {
            uint64_t c = eval_dom_q1(doc);
            double t2 = bench_now_ms();
            bench_do_not_optimize_u64(c);
            parse_ms[i] = t1 - t0;
            query_ms[i] = t2 - t1;
            total_ms[i] = (t1 - t0) + (t2 - t1);
            verify.has_q1_mesh_heading_count = 1;
            verify.q1_mesh_heading_count = c;
        } else if (strcmp(workload, "q2") == 0) {
            uint64_t c = eval_dom_q2(doc);
            double t2 = bench_now_ms();
            bench_do_not_optimize_u64(c);
            parse_ms[i] = t1 - t0;
            query_ms[i] = t2 - t1;
            total_ms[i] = (t1 - t0) + (t2 - t1);
            verify.has_q2_major_descriptor_count = 1;
            verify.q2_major_descriptor_count = c;
        } else {
            Q3Result r = eval_dom_q3(doc);
            double t2 = bench_now_ms();
            bench_do_not_optimize_u64(r.fnv1a);
            parse_ms[i] = t1 - t0;
            query_ms[i] = t2 - t1;
            total_ms[i] = (t1 - t0) + (t2 - t1);
            verify.has_q3 = 1;
            verify.q3_abstract_count = r.abstract_count;
            verify.q3_text_bytes = r.text_bytes;
            verify.q3_fnv1a = r.fnv1a;
        }
        xmlFreeDoc(doc);
    }

    uint64_t rss = bench_peak_rss_kb();
    BenchStats st_parse = bench_compute_stats(parse_ms, args->iters, file_bytes);
    BenchStats st_query = bench_compute_stats(query_ms, args->iters, file_bytes);
    BenchStats st_total = bench_compute_stats(total_ms, args->iters, file_bytes);

    bench_emit_json_line("libxml2-dom", args->runtime, args->tier, workload, "parse", 1, file_bytes, args->warmup, args->iters, &st_parse, rss, &verify);
    bench_emit_json_line("libxml2-dom", args->runtime, args->tier, workload, "query", 1, file_bytes, args->warmup, args->iters, &st_query, rss, &verify);
    bench_emit_json_line("libxml2-dom", args->runtime, args->tier, workload, "total", 1, file_bytes, args->warmup, args->iters, &st_total, rss, &verify);

    free(parse_ms);
    free(query_ms);
    free(total_ms);
    return 0;
}

int main(int argc, char **argv) {
    BenchArgs args;
    if (bench_parse_cli(argc, argv, "libxml2", LIBXML2_DEFAULT_RUNTIME, &args) != 0) {
        return 2;
    }

    int is_all = strcmp(args.engine, "libxml2") == 0;
    int is_reader = strcmp(args.engine, "libxml2-reader") == 0;
    int is_dom = strcmp(args.engine, "libxml2-dom") == 0;
    if (!is_all && !is_reader && !is_dom) {
        fprintf(stderr, "libxml2_bench supports --engine libxml2|libxml2-reader|libxml2-dom (got %s)\n", args.engine);
        return 2;
    }

    size_t file_bytes = 0;
    unsigned char *buf = bench_load_file(args.file_path, &file_bytes);
    if (!buf) {
        return 1;
    }
    if (file_bytes > (size_t)INT_MAX) {
        fprintf(stderr, "libxml2 buffer size %zu exceeds INT_MAX\n", file_bytes);
        free(buf);
        return 1;
    }

    xmlInitParser();
    int rc = 0;

    if (args.tier == 1) {
        if (strcmp(args.workload, "scan") != 0 && strcmp(args.workload, "all") != 0) {
            fprintf(stderr, "tier 1 only supports --workload scan (got %s)\n", args.workload);
            rc = 2;
        } else {
            double *samples = (double *)malloc((size_t)args.iters * sizeof(double));
            if (!samples) {
                fprintf(stderr, "out of memory\n");
                rc = 1;
            } else {
                Tier1Result last;
                memset(&last, 0, sizeof(last));
                for (int i = 0; i < args.warmup && rc == 0; i++) {
                    Tier1Result tmp;
                    if (run_reader_tier1(buf, (int)file_bytes, &tmp) != 0) {
                        rc = 1;
                        break;
                    }
                    bench_do_not_optimize_u64(tmp.total_text_bytes);
                }
                for (int i = 0; i < args.iters && rc == 0; i++) {
                    double t0 = bench_now_ms();
                    if (run_reader_tier1(buf, (int)file_bytes, &last) != 0) {
                        rc = 1;
                        break;
                    }
                    double t1 = bench_now_ms();
                    samples[i] = t1 - t0;
                    bench_do_not_optimize_u64(last.total_text_bytes);
                }
                if (rc == 0) {
                    BenchVerify verify;
                    memset(&verify, 0, sizeof(verify));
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

                    BenchStats stats = bench_compute_stats(samples, args.iters, file_bytes);
                    bench_emit_json_line(
                        "libxml2",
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
                free(samples);
            }
        }
    } else if (args.tier == 2) {
        const char *workloads[3];
        int num_workloads = 0;
        if (strcmp(args.workload, "all") == 0) {
            workloads[0] = "q1";
            workloads[1] = "q2";
            workloads[2] = "q3";
            num_workloads = 3;
        } else if (strcmp(args.workload, "q1") == 0 ||
                   strcmp(args.workload, "q2") == 0 ||
                   strcmp(args.workload, "q3") == 0) {
            workloads[0] = args.workload;
            num_workloads = 1;
        } else {
            fprintf(stderr, "tier 2 does not support --workload %s\n", args.workload);
            rc = 2;
        }

        if (rc == 0 && (is_all || is_reader)) {
            for (int w = 0; w < num_workloads && rc == 0; w++) {
                if (bench_reader_tier2_workload(&args, buf, file_bytes, workloads[w]) != 0) {
                    rc = 1;
                }
            }
        }
        if (rc == 0 && (is_all || is_dom)) {
            for (int w = 0; w < num_workloads && rc == 0; w++) {
                if (bench_dom_tier2_workload(&args, buf, file_bytes, workloads[w]) != 0) {
                    rc = 1;
                }
            }
        }
    } else {
        fprintf(stderr, "libxml2_bench supports --tier 1 and --tier 2 (got %d)\n", args.tier);
        rc = 2;
    }

    xmlCleanupParser();
    free(buf);
    return rc;
}
