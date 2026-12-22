#ifndef PUBMED_BENCH_COMMON_H
#define PUBMED_BENCH_COMMON_H

#include <inttypes.h>
#include <math.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/resource.h>
#include <time.h>

#ifdef __cplusplus
extern "C" {
#endif

#define BENCH_STR_HELPER(x) #x
#define BENCH_STR(x) BENCH_STR_HELPER(x)

#define BENCH_FNV1A_OFFSET UINT64_C(0xcbf29ce484222325)
#define BENCH_FNV1A_PRIME  UINT64_C(0x00000100000001b3)

typedef struct {
    const char *engine;
    const char *runtime;
    const char *file_path;
    int tier;
    const char *workload;
    int warmup;
    int iters;
    int threads;
    int verify;
} BenchArgs;

typedef struct {
    double min_ms;
    double median_ms;
    double p95_ms;
    double gib_per_s;
    double gb_per_s;
} BenchStats;

typedef struct {
    int has_element_count;
    uint64_t element_count;
    int has_attribute_count;
    uint64_t attribute_count;
    int has_text_node_count;
    uint64_t text_node_count;
    int has_total_text_bytes;
    uint64_t total_text_bytes;
    int has_non_ws_text_node_count;
    uint64_t non_ws_text_node_count;
    int has_non_ws_text_bytes;
    uint64_t non_ws_text_bytes;
    const char *text_bytes_mode; /* NULL if omitted */
    int has_q1_mesh_heading_count;
    uint64_t q1_mesh_heading_count;
    int has_q2_major_descriptor_count;
    uint64_t q2_major_descriptor_count;
    int has_q3;
    uint64_t q3_abstract_count;
    uint64_t q3_text_bytes;
    uint64_t q3_fnv1a;
} BenchVerify;

static inline void bench_do_not_optimize_u64(uint64_t v) {
    volatile uint64_t sink = v;
    (void)sink;
}

static inline double bench_now_ms(void) {
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return (double)ts.tv_sec * 1000.0 + (double)ts.tv_nsec * 1e-6;
}

static inline uint64_t bench_peak_rss_kb(void) {
    /* Prefer /proc/self/status VmHWM on Linux (reset cleanly across execve, unlike
     * getrusage(RUSAGE_SELF).ru_maxrss which can inherit a parent runner's RSS). */
    FILE *f = fopen("/proc/self/status", "r");
    if (f) {
        char line[256];
        while (fgets(line, (int)sizeof(line), f) != NULL) {
            if (strncmp(line, "VmHWM:", 6) == 0) {
                unsigned long long kb = 0;
                if (sscanf(line + 6, "%llu", &kb) == 1 && kb > 0) {
                    fclose(f);
                    return (uint64_t)kb;
                }
            }
        }
        fclose(f);
    }
    struct rusage ru;
    if (getrusage(RUSAGE_SELF, &ru) == 0 && ru.ru_maxrss > 0) {
        return (uint64_t)ru.ru_maxrss;
    }
    return 0;
}

static inline void bench_fnv1a_update_cstr(uint64_t *hash, uint64_t *bytes, const char *s) {
    uint64_t h = *hash;
    uint64_t n = *bytes;
    const unsigned char *p = (const unsigned char *)s;
    while (*p != '\0') {
        h ^= (uint64_t)(*p);
        h *= BENCH_FNV1A_PRIME;
        p++;
        n++;
    }
    *hash = h;
    *bytes = n;
}

static inline unsigned char *bench_load_file(const char *path, size_t *out_len) {
    FILE *f = fopen(path, "rb");
    if (!f) {
        fprintf(stderr, "failed to open file: %s\n", path);
        return NULL;
    }
    if (fseek(f, 0, SEEK_END) != 0) {
        fprintf(stderr, "fseek failed on: %s\n", path);
        fclose(f);
        return NULL;
    }
    long sz = ftell(f);
    if (sz < 0) {
        fprintf(stderr, "ftell failed on: %s\n", path);
        fclose(f);
        return NULL;
    }
    if (fseek(f, 0, SEEK_SET) != 0) {
        fprintf(stderr, "fseek(0) failed on: %s\n", path);
        fclose(f);
        return NULL;
    }
    size_t len = (size_t)sz;
    unsigned char *buf = (unsigned char *)malloc(len > 0 ? len : 1);
    if (!buf) {
        fprintf(stderr, "out of memory allocating %zu bytes\n", len);
        fclose(f);
        return NULL;
    }
    size_t read_total = 0;
    while (read_total < len) {
        size_t n = fread(buf + read_total, 1, len - read_total, f);
        if (n == 0) {
            fprintf(stderr, "short read on %s (%zu / %zu bytes)\n", path, read_total, len);
            free(buf);
            fclose(f);
            return NULL;
        }
        read_total += n;
    }
    fclose(f);
    *out_len = len;
    return buf;
}

static inline int bench_cmp_double(const void *a, const void *b) {
    double da = *(const double *)a;
    double db = *(const double *)b;
    if (da < db) return -1;
    if (da > db) return 1;
    return 0;
}

static inline BenchStats bench_compute_stats(const double *samples, int n, size_t file_bytes) {
    BenchStats st;
    memset(&st, 0, sizeof(st));
    if (n <= 0) {
        return st;
    }
    double *sorted = (double *)malloc((size_t)n * sizeof(double));
    if (!sorted) {
        fprintf(stderr, "out of memory sorting samples\n");
        exit(1);
    }
    memcpy(sorted, samples, (size_t)n * sizeof(double));
    qsort(sorted, (size_t)n, sizeof(double), bench_cmp_double);

    st.min_ms = sorted[0];
    if ((n % 2) == 1) {
        st.median_ms = sorted[n / 2];
    } else {
        st.median_ms = (sorted[n / 2 - 1] + sorted[n / 2]) * 0.5;
    }
    int p95_idx = (int)ceil(0.95 * (double)n) - 1;
    if (p95_idx < 0) p95_idx = 0;
    if (p95_idx >= n) p95_idx = n - 1;
    st.p95_ms = sorted[p95_idx];

    double secs = st.median_ms / 1000.0;
    if (secs > 0.0) {
        st.gib_per_s = ((double)file_bytes / 1073741824.0) / secs;
        st.gb_per_s = ((double)file_bytes / 1000000000.0) / secs;
    }
    free(sorted);
    return st;
}

static inline int bench_parse_cli(
    int argc,
    char **argv,
    const char *default_engine,
    const char *default_runtime,
    BenchArgs *out
) {
    memset(out, 0, sizeof(*out));
    out->engine = default_engine;
    out->runtime = default_runtime;
    out->file_path = NULL;
    out->tier = 0;
    out->workload = NULL;
    out->warmup = 3;
    out->iters = 20;
    out->threads = 1;
    out->verify = 0;

    for (int i = 1; i < argc; i++) {
        const char *arg = argv[i];
        if (strcmp(arg, "--engine") == 0) {
            if (++i >= argc) { fprintf(stderr, "--engine requires a value\n"); return -1; }
            out->engine = argv[i];
        } else if (strcmp(arg, "--runtime-label") == 0) {
            if (++i >= argc) { fprintf(stderr, "--runtime-label requires a value\n"); return -1; }
            out->runtime = argv[i];
        } else if (strcmp(arg, "--file") == 0) {
            if (++i >= argc) { fprintf(stderr, "--file requires a value\n"); return -1; }
            out->file_path = argv[i];
        } else if (strcmp(arg, "--tier") == 0) {
            if (++i >= argc) { fprintf(stderr, "--tier requires a value\n"); return -1; }
            out->tier = atoi(argv[i]);
            if (out->tier < 1 || out->tier > 3) {
                fprintf(stderr, "--tier must be 1, 2, or 3\n");
                return -1;
            }
        } else if (strcmp(arg, "--workload") == 0) {
            if (++i >= argc) { fprintf(stderr, "--workload requires a value\n"); return -1; }
            out->workload = argv[i];
            if (strcmp(out->workload, "scan") != 0 &&
                strcmp(out->workload, "q1") != 0 &&
                strcmp(out->workload, "q2") != 0 &&
                strcmp(out->workload, "q3") != 0 &&
                strcmp(out->workload, "all") != 0) {
                fprintf(stderr, "invalid --workload: %s\n", out->workload);
                return -1;
            }
        } else if (strcmp(arg, "--warmup") == 0) {
            if (++i >= argc) { fprintf(stderr, "--warmup requires a value\n"); return -1; }
            out->warmup = atoi(argv[i]);
            if (out->warmup < 0) { fprintf(stderr, "--warmup must be >= 0\n"); return -1; }
        } else if (strcmp(arg, "--iters") == 0) {
            if (++i >= argc) { fprintf(stderr, "--iters requires a value\n"); return -1; }
            out->iters = atoi(argv[i]);
            if (out->iters < 1) { fprintf(stderr, "--iters must be >= 1\n"); return -1; }
        } else if (strcmp(arg, "--threads") == 0) {
            if (++i >= argc) { fprintf(stderr, "--threads requires a value\n"); return -1; }
            out->threads = atoi(argv[i]);
            if (out->threads < 1) { fprintf(stderr, "--threads must be >= 1\n"); return -1; }
        } else if (strcmp(arg, "--verify") == 0) {
            out->verify = 1;
        } else if (strcmp(arg, "--help") == 0 || strcmp(arg, "-h") == 0) {
            fprintf(stderr,
                "Usage: --engine <name> --file <path> --tier <1|2|3> "
                "[--workload <scan|q1|q2|q3|all>] [--warmup <3>] [--iters <20>] "
                "[--threads <1>] [--runtime-label <label>] [--verify]\n");
            return -1;
        } else {
            fprintf(stderr, "unknown argument: %s\n", arg);
            return -1;
        }
    }

    if (!out->file_path) {
        fprintf(stderr, "missing required --file <path>\n");
        return -1;
    }
    if (out->tier == 0) {
        fprintf(stderr, "missing required --tier <1|2|3>\n");
        return -1;
    }
    if (!out->workload) {
        out->workload = (out->tier == 2) ? "all" : "scan";
    }
    if (out->verify) {
        out->warmup = 0;
        out->iters = 1;
    }
    return 0;
}

static inline void bench_print_json_escaped(const char *s) {
    putchar('"');
    for (; *s != '\0'; s++) {
        unsigned char c = (unsigned char)*s;
        if (c == '"') {
            fputs("\\\"", stdout);
        } else if (c == '\\') {
            fputs("\\\\", stdout);
        } else if (c == '\n') {
            fputs("\\n", stdout);
        } else if (c == '\r') {
            fputs("\\r", stdout);
        } else if (c == '\t') {
            fputs("\\t", stdout);
        } else if (c < 0x20) {
            printf("\\u%04x", (unsigned int)c);
        } else {
            putchar((int)c);
        }
    }
    putchar('"');
}

static inline void bench_emit_json_line(
    const char *engine,
    const char *runtime,
    int tier,
    const char *workload,
    const char *phase,
    int threads,
    size_t file_bytes,
    int warmup,
    int iters,
    const BenchStats *stats,
    uint64_t peak_rss_kb,
    const BenchVerify *verify
) {
    fputs("{\"engine\":", stdout);
    bench_print_json_escaped(engine);
    fputs(",\"runtime\":", stdout);
    bench_print_json_escaped(runtime);
    printf(
        ",\"tier\":%d,\"workload\":\"%s\",\"phase\":\"%s\",\"threads\":%d,"
        "\"file_bytes\":%zu,\"warmup\":%d,\"iters\":%d,"
        "\"median_ms\":%.6f,\"min_ms\":%.6f,\"p95_ms\":%.6f,"
        "\"gib_per_s\":%.6f,\"gb_per_s\":%.6f,"
        "\"peak_rss_kb\":%" PRIu64 ",\"managed_alloc_bytes\":null,"
        "\"doctype_prolog_skipped\":false,\"verify\":{",
        tier,
        workload,
        phase,
        threads,
        file_bytes,
        warmup,
        iters,
        stats->median_ms,
        stats->min_ms,
        stats->p95_ms,
        stats->gib_per_s,
        stats->gb_per_s,
        peak_rss_kb
    );

    int first = 1;
    if (verify->has_element_count) {
        printf("%s\"element_count\":%" PRIu64, first ? "" : ",", verify->element_count);
        first = 0;
    }
    if (verify->has_attribute_count) {
        printf("%s\"attribute_count\":%" PRIu64, first ? "" : ",", verify->attribute_count);
        first = 0;
    }
    if (verify->has_text_node_count) {
        printf("%s\"text_node_count\":%" PRIu64, first ? "" : ",", verify->text_node_count);
        first = 0;
    }
    if (verify->has_total_text_bytes) {
        printf("%s\"total_text_bytes\":%" PRIu64, first ? "" : ",", verify->total_text_bytes);
        first = 0;
    }
    if (verify->has_non_ws_text_node_count) {
        printf("%s\"non_ws_text_node_count\":%" PRIu64, first ? "" : ",", verify->non_ws_text_node_count);
        first = 0;
    }
    if (verify->has_non_ws_text_bytes) {
        printf("%s\"non_ws_text_bytes\":%" PRIu64, first ? "" : ",", verify->non_ws_text_bytes);
        first = 0;
    }
    if (verify->text_bytes_mode != NULL) {
        printf("%s\"text_bytes_mode\":\"%s\"", first ? "" : ",", verify->text_bytes_mode);
        first = 0;
    }
    if (verify->has_q1_mesh_heading_count) {
        printf("%s\"q1_mesh_heading_count\":%" PRIu64, first ? "" : ",", verify->q1_mesh_heading_count);
        first = 0;
    }
    if (verify->has_q2_major_descriptor_count) {
        printf("%s\"q2_major_descriptor_count\":%" PRIu64, first ? "" : ",", verify->q2_major_descriptor_count);
        first = 0;
    }
    if (verify->has_q3) {
        printf(
            "%s\"q3_abstract_count\":%" PRIu64 ",\"q3_text_bytes\":%" PRIu64 ",\"q3_fnv1a\":\"0x%016" PRIx64 "\"",
            first ? "" : ",",
            verify->q3_abstract_count,
            verify->q3_text_bytes,
            verify->q3_fnv1a
        );
    }

    fputs("}}\n", stdout);
    fflush(stdout);
}

#ifdef __cplusplus
}
#endif

#endif /* PUBMED_BENCH_COMMON_H */
