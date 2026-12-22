/*
 * AegisCoreClrRunner native x86_64 host for macOS Barotrauma libcoreclr.dylib.
 *
 * Compiles with:
 *   clang -arch x86_64 -O2 -Wall -Wextra -o tools/AegisCoreClrRunner/bin/aegis_coreclr_host tools/AegisCoreClrRunner/host.c -ldl
 *
 * Usage:
 *   aegis_coreclr_host <baro_dir> <runner_dll> <mode: client|server|smoke> <plugin_dll> <repo_root>
 */

#include <dirent.h>
#include <dlfcn.h>
#include <limits.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <strings.h>
#include <sys/stat.h>

typedef int (*coreclr_initialize_fn)(
    const char *exePath,
    const char *appDomainFriendlyName,
    int propertyCount,
    const char **propertyKeys,
    const char **propertyValues,
    void **hostHandle,
    unsigned int *domainId);

typedef int (*coreclr_create_delegate_fn)(
    void *hostHandle,
    unsigned int domainId,
    const char *entryPointAssemblyName,
    const char *entryPointTypeName,
    const char *entryPointMethodName,
    void **delegate);

typedef int (*coreclr_shutdown_2_fn)(
    void *hostHandle,
    unsigned int domainId,
    int *latchedExitCode);

typedef int (*runner_entry_fn)(
    const char *mode,
    const char *pluginDllPath,
    const char *repoRoot,
    const char *baroDir);

typedef struct {
    char *data;
    size_t len;
    size_t cap;
} StrBuf;

static int sb_append(StrBuf *sb, const char *s) {
    size_t add = strlen(s);
    if (sb->len + add + 1 > sb->cap) {
        size_t next_cap = sb->cap ? sb->cap * 2 : 65536;
        while (next_cap < sb->len + add + 1) {
            next_cap *= 2;
        }
        char *next = (char *)realloc(sb->data, next_cap);
        if (!next) {
            return -1;
        }
        sb->data = next;
        sb->cap = next_cap;
    }
    memcpy(sb->data + sb->len, s, add);
    sb->len += add;
    sb->data[sb->len] = '\0';
    return 0;
}

static int sb_append_path(StrBuf *sb, const char *path) {
    if (sb->len > 0) {
        if (sb_append(sb, ":") != 0) {
            return -1;
        }
    }
    return sb_append(sb, path);
}

static int ends_with_ci(const char *str, const char *suffix) {
    size_t slen = strlen(str);
    size_t suflen = strlen(suffix);
    if (suflen > slen) {
        return 0;
    }
    return strcasecmp(str + slen - suflen, suffix) == 0;
}

static int starts_with_ci(const char *str, const char *prefix) {
    size_t plen = strlen(prefix);
    return strncasecmp(str, prefix, plen) == 0;
}

static int build_tpa_list(const char *baro_dir, const char *runner_dll, const char *mode, StrBuf *tpa) {
    DIR *dir = opendir(baro_dir);
    if (!dir) {
        fprintf(stderr, "[host] ERROR: Failed to open Barotrauma dir: %s\n", baro_dir);
        return -1;
    }

    int is_server = (strcasecmp(mode, "server") == 0);
    int is_client = !is_server;

    struct dirent *ent;
    char full_path[PATH_MAX];
    while ((ent = readdir(dir)) != NULL) {
        const char *name = ent->d_name;
        if (!ends_with_ci(name, ".dll")) {
            continue;
        }

        /* Keep Client and Server host assemblies strictly isolated */
        if (is_client && strcasecmp(name, "DedicatedServer.dll") == 0) {
            continue;
        }
        if (is_server && (strcasecmp(name, "Barotrauma.dll") == 0 || starts_with_ci(name, "MonoGame.Framework."))) {
            continue;
        }

        /* Never accidentally pull a mod plugin DLL into the default TPA */
        if (starts_with_ci(name, "AegisEnergyShields")) {
            continue;
        }

        int n = snprintf(full_path, sizeof(full_path), "%s/%s", baro_dir, name);
        if (n < 0 || (size_t)n >= sizeof(full_path)) {
            closedir(dir);
            return -1;
        }

        struct stat st;
        if (stat(full_path, &st) == 0 && S_ISREG(st.st_mode)) {
            if (sb_append_path(tpa, full_path) != 0) {
                closedir(dir);
                return -1;
            }
        }
    }

    closedir(dir);

    /* Append the managed runner assembly itself so coreclr_create_delegate resolves it in default ALC */
    if (sb_append_path(tpa, runner_dll) != 0) {
        return -1;
    }

    return 0;
}

int main(int argc, char **argv) {
    if (argc != 6) {
        fprintf(stderr, "Usage: %s <baro_dir> <runner_dll> <mode: client|server|smoke> <plugin_dll> <repo_root>\n", argv[0]);
        return 2;
    }

    const char *baro_dir = argv[1];
    const char *runner_dll = argv[2];
    const char *mode = argv[3];
    const char *plugin_dll = argv[4];
    const char *repo_root = argv[5];

    char libcoreclr_path[PATH_MAX];
    int path_len = snprintf(libcoreclr_path, sizeof(libcoreclr_path), "%s/libcoreclr.dylib", baro_dir);
    if (path_len < 0 || (size_t)path_len >= sizeof(libcoreclr_path)) {
        fprintf(stderr, "[host] ERROR: libcoreclr.dylib path exceeds PATH_MAX.\n");
        return 1;
    }

    void *coreclr = dlopen(libcoreclr_path, RTLD_NOW | RTLD_LOCAL);
    if (!coreclr) {
        fprintf(stderr, "[host] ERROR: dlopen(%s) failed: %s\n", libcoreclr_path, dlerror());
        return 1;
    }

    coreclr_initialize_fn init_fn = (coreclr_initialize_fn)dlsym(coreclr, "coreclr_initialize");
    coreclr_create_delegate_fn create_delegate_fn = (coreclr_create_delegate_fn)dlsym(coreclr, "coreclr_create_delegate");
    coreclr_shutdown_2_fn shutdown_fn = (coreclr_shutdown_2_fn)dlsym(coreclr, "coreclr_shutdown_2");

    if (!init_fn || !create_delegate_fn || !shutdown_fn) {
        fprintf(stderr, "[host] ERROR: Failed to resolve CoreCLR symbols from %s\n", libcoreclr_path);
        dlclose(coreclr);
        return 1;
    }

    StrBuf tpa = {0};
    if (build_tpa_list(baro_dir, runner_dll, mode, &tpa) != 0 || !tpa.data) {
        fprintf(stderr, "[host] ERROR: Failed to build TRUSTED_PLATFORM_ASSEMBLIES list.\n");
        free(tpa.data);
        dlclose(coreclr);
        return 1;
    }

    char runner_dir[PATH_MAX];
    strncpy(runner_dir, runner_dll, sizeof(runner_dir) - 1);
    runner_dir[sizeof(runner_dir) - 1] = '\0';
    char *last_slash = strrchr(runner_dir, '/');
    if (last_slash) {
        *last_slash = '\0';
    } else {
        strcpy(runner_dir, ".");
    }

    char app_paths[PATH_MAX * 2 + 4];
    int app_paths_len = snprintf(app_paths, sizeof(app_paths), "%s:%s", baro_dir, runner_dir);
    if (app_paths_len < 0 || (size_t)app_paths_len >= sizeof(app_paths)) {
        fprintf(stderr, "[host] ERROR: APP_PATHS exceeds buffer size.\n");
        free(tpa.data);
        dlclose(coreclr);
        return 1;
    }

    char base_dir[PATH_MAX + 2];
    int base_dir_len = snprintf(base_dir, sizeof(base_dir), "%s/", baro_dir);
    if (base_dir_len < 0 || (size_t)base_dir_len >= sizeof(base_dir)) {
        fprintf(stderr, "[host] ERROR: APP_CONTEXT_BASE_DIRECTORY exceeds buffer size.\n");
        free(tpa.data);
        dlclose(coreclr);
        return 1;
    }

    const char *prop_keys[] = {
        "TRUSTED_PLATFORM_ASSEMBLIES",
        "APP_PATHS",
        "APP_NI_PATHS",
        "NATIVE_DLL_SEARCH_DIRECTORIES",
        "APP_CONTEXT_BASE_DIRECTORY"
    };
    const char *prop_values[] = {
        tpa.data,
        app_paths,
        app_paths,
        baro_dir,
        base_dir
    };

    const char *host_exe_name = (strcasecmp(mode, "server") == 0) ? "DedicatedServer" : "Barotrauma";
    char exe_path[PATH_MAX];
    int exe_path_len = snprintf(exe_path, sizeof(exe_path), "%s/%s", baro_dir, host_exe_name);
    if (exe_path_len < 0 || (size_t)exe_path_len >= sizeof(exe_path)) {
        fprintf(stderr, "[host] ERROR: exe_path exceeds PATH_MAX.\n");
        free(tpa.data);
        dlclose(coreclr);
        return 1;
    }

    void *host_handle = NULL;
    unsigned int domain_id = 0;

    int hr = init_fn(
        exe_path,
        "AegisCoreClrRunner",
        (int)(sizeof(prop_keys) / sizeof(prop_keys[0])),
        prop_keys,
        prop_values,
        &host_handle,
        &domain_id);

    free(tpa.data);

    if (hr < 0) {
        fprintf(stderr, "[host] ERROR: coreclr_initialize failed (hr=0x%08x)\n", (unsigned int)hr);
        dlclose(coreclr);
        return 1;
    }

    runner_entry_fn entry_fn = NULL;
    hr = create_delegate_fn(
        host_handle,
        domain_id,
        "AegisCoreClrRunner",
        "AegisCoreClrRunner.Runner",
        "RunFromNative",
        (void **)&entry_fn);

    if (hr < 0 || !entry_fn) {
        fprintf(stderr, "[host] ERROR: coreclr_create_delegate failed (hr=0x%08x)\n", (unsigned int)hr);
        int latched = 0;
        shutdown_fn(host_handle, domain_id, &latched);
        dlclose(coreclr);
        return 1;
    }

    int rc = entry_fn(mode, plugin_dll, repo_root, baro_dir);

    int latched_exit = 0;
    int shut_hr = shutdown_fn(host_handle, domain_id, &latched_exit);
    dlclose(coreclr);

    if (shut_hr < 0) {
        fprintf(stderr, "[host] ERROR: coreclr_shutdown_2 failed (hr=0x%08x, latched_exit=%d)\n", (unsigned int)shut_hr, latched_exit);
        return rc != 0 ? rc : 1;
    }
    if (rc == 0 && latched_exit != 0) {
        fprintf(stderr, "[host] ERROR: CoreCLR shutdown latched non-zero exit code: %d\n", latched_exit);
        return latched_exit;
    }

    return rc;
}
