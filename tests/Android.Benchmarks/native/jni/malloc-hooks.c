// Counts native heap operations through bionic's malloc hooks (API 28+).
// Hooks are active only when the process starts with LIBC_HOOKS_ENABLE=1:
// https://android.googlesource.com/platform/bionic/+/main/libc/malloc_hooks/README.md
//
// Only allocations on the tracked benchmark thread are counted; other threads
// pay one relaxed load before forwarding to the original hooks. The hooks still
// dispatch every allocation, so compare timings from runs without hooks.
// They must not call back into libc's malloc API: libc strips heap pointer tags
// before dispatching to the hooks, and functions such as malloc_usable_size ()
// abort on the untagged pointers.

#include <dlfcn.h>
#include <stdatomic.h>
#include <stddef.h>
#include <stdint.h>
#include <sys/types.h>
#include <unistd.h>

typedef void* (*malloc_hook_t) (size_t, const void*);
typedef void* (*realloc_hook_t) (void*, size_t, const void*);
typedef void (*free_hook_t) (void*, const void*);
typedef void* (*memalign_hook_t) (size_t, size_t, const void*);

typedef struct {
	uint64_t thread_alloc_count;
	uint64_t thread_alloc_bytes;
	uint64_t thread_free_count;
} malloc_hook_stats;

// Other threads may call the counting hooks as soon as each hook pointer is
// swapped, so the forwarding pointers are published with release ordering.
static _Atomic (malloc_hook_t)   orig_malloc;
static _Atomic (realloc_hook_t)  orig_realloc;
static _Atomic (free_hook_t)     orig_free;
static _Atomic (memalign_hook_t) orig_memalign;

static _Atomic uint64_t thread_alloc_count;
static _Atomic uint64_t thread_alloc_bytes;
static _Atomic uint64_t thread_free_count;
static _Atomic pid_t    tracked_tid;

static int is_tracked_thread (void)
{
	pid_t tid = atomic_load_explicit (&tracked_tid, memory_order_relaxed);
	return tid != 0 && tid == gettid ();
}

static void record_alloc (void *ptr, size_t size)
{
	if (ptr == NULL)
		return;
	if (is_tracked_thread ()) {
		atomic_fetch_add_explicit (&thread_alloc_count, 1, memory_order_relaxed);
		atomic_fetch_add_explicit (&thread_alloc_bytes, size, memory_order_relaxed);
	}
}

static void record_free (void *ptr)
{
	if (ptr == NULL)
		return;
	if (is_tracked_thread ())
		atomic_fetch_add_explicit (&thread_free_count, 1, memory_order_relaxed);
}

static void* counting_malloc (size_t size, const void *caller)
{
	void *ptr = atomic_load_explicit (&orig_malloc, memory_order_acquire) (size, caller);
	record_alloc (ptr, size);
	return ptr;
}

static void* counting_realloc (void *ptr, size_t size, const void *caller)
{
	// realloc (p, 0) frees p and realloc (NULL, n) allocates; otherwise a
	// successful call releases the old block and returns a new one.
	void *result = atomic_load_explicit (&orig_realloc, memory_order_acquire) (ptr, size, caller);
	if (ptr != NULL && (result != NULL || size == 0))
		record_free (ptr);
	record_alloc (result, size);
	return result;
}

static void counting_free (void *ptr, const void *caller)
{
	record_free (ptr);
	atomic_load_explicit (&orig_free, memory_order_acquire) (ptr, caller);
}

static void* counting_memalign (size_t alignment, size_t size, const void *caller)
{
	void *ptr = atomic_load_explicit (&orig_memalign, memory_order_acquire) (alignment, size, caller);
	record_alloc (ptr, size);
	return ptr;
}

// Returns 1 when the hooks were installed, 0 when malloc hooks are not enabled.
__attribute__ ((visibility ("default")))
int bdn_malloc_hooks_install (void)
{
	malloc_hook_t volatile   *malloc_hook   = dlsym (RTLD_DEFAULT, "__malloc_hook");
	realloc_hook_t volatile  *realloc_hook  = dlsym (RTLD_DEFAULT, "__realloc_hook");
	free_hook_t volatile     *free_hook     = dlsym (RTLD_DEFAULT, "__free_hook");
	memalign_hook_t volatile *memalign_hook = dlsym (RTLD_DEFAULT, "__memalign_hook");

	if (malloc_hook == NULL || realloc_hook == NULL || free_hook == NULL || memalign_hook == NULL)
		return 0;
	if (*malloc_hook == counting_malloc)
		return 1;
	if (*malloc_hook == NULL || *realloc_hook == NULL || *free_hook == NULL || *memalign_hook == NULL)
		return 0;

	atomic_store_explicit (&orig_malloc, *malloc_hook, memory_order_relaxed);
	atomic_store_explicit (&orig_realloc, *realloc_hook, memory_order_relaxed);
	atomic_store_explicit (&orig_free, *free_hook, memory_order_relaxed);
	atomic_store_explicit (&orig_memalign, *memalign_hook, memory_order_relaxed);

	// Blocks allocated before installation may be freed through the counting
	// hooks, and other threads may allocate and free through different hooks
	// while they are swapped; both forward to the same allocator. Release
	// stores order the forwarding pointers above before each hook.
	__atomic_store_n (malloc_hook, counting_malloc, __ATOMIC_RELEASE);
	__atomic_store_n (realloc_hook, counting_realloc, __ATOMIC_RELEASE);
	__atomic_store_n (memalign_hook, counting_memalign, __ATOMIC_RELEASE);
	__atomic_store_n (free_hook, counting_free, __ATOMIC_RELEASE);
	return 1;
}

__attribute__ ((visibility ("default")))
void bdn_malloc_hooks_track_thread (pid_t tid)
{
	atomic_store_explicit (&tracked_tid, tid, memory_order_relaxed);
}

__attribute__ ((visibility ("default")))
void bdn_malloc_hooks_read (malloc_hook_stats *stats)
{
	stats->thread_alloc_count = atomic_load_explicit (&thread_alloc_count, memory_order_relaxed);
	stats->thread_alloc_bytes = atomic_load_explicit (&thread_alloc_bytes, memory_order_relaxed);
	stats->thread_free_count  = atomic_load_explicit (&thread_free_count, memory_order_relaxed);
}
