// Counts native heap operations through bionic's malloc hooks (API 28+).
// Hooks are active only when the process starts with LIBC_HOOKS_ENABLE=1:
// https://android.googlesource.com/platform/bionic/+/main/libc/malloc_hooks/README.md
//
// The hook functions only update atomic counters and forward to the original
// hooks, so they are safe to call from any thread, including runtime threads.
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
	uint64_t alloc_count;
	uint64_t alloc_bytes;
	uint64_t free_count;
	uint64_t thread_alloc_count;
	uint64_t thread_alloc_bytes;
	uint64_t thread_free_count;
} malloc_hook_stats;

static malloc_hook_t   orig_malloc;
static realloc_hook_t  orig_realloc;
static free_hook_t     orig_free;
static memalign_hook_t orig_memalign;

static _Atomic uint64_t alloc_count;
static _Atomic uint64_t alloc_bytes;
static _Atomic uint64_t free_count;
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
	atomic_fetch_add_explicit (&alloc_count, 1, memory_order_relaxed);
	atomic_fetch_add_explicit (&alloc_bytes, size, memory_order_relaxed);
	if (is_tracked_thread ()) {
		atomic_fetch_add_explicit (&thread_alloc_count, 1, memory_order_relaxed);
		atomic_fetch_add_explicit (&thread_alloc_bytes, size, memory_order_relaxed);
	}
}

static void record_free (void *ptr)
{
	if (ptr == NULL)
		return;
	atomic_fetch_add_explicit (&free_count, 1, memory_order_relaxed);
	if (is_tracked_thread ())
		atomic_fetch_add_explicit (&thread_free_count, 1, memory_order_relaxed);
}

static void* counting_malloc (size_t size, const void *caller)
{
	void *ptr = orig_malloc (size, caller);
	record_alloc (ptr, size);
	return ptr;
}

static void* counting_realloc (void *ptr, size_t size, const void *caller)
{
	// realloc (p, 0) frees p and realloc (NULL, n) allocates; otherwise a
	// successful call releases the old block and returns a new one.
	void *result = orig_realloc (ptr, size, caller);
	if (ptr != NULL && (result != NULL || size == 0))
		record_free (ptr);
	record_alloc (result, size);
	return result;
}

static void counting_free (void *ptr, const void *caller)
{
	record_free (ptr);
	orig_free (ptr, caller);
}

static void* counting_memalign (size_t alignment, size_t size, const void *caller)
{
	void *ptr = orig_memalign (alignment, size, caller);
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

	orig_malloc   = *malloc_hook;
	orig_realloc  = *realloc_hook;
	orig_free     = *free_hook;
	orig_memalign = *memalign_hook;

	// Blocks allocated before installation may be freed through the counting
	// hooks; that only skews absolute totals, and callers compare deltas.
	*malloc_hook   = counting_malloc;
	*realloc_hook  = counting_realloc;
	*memalign_hook = counting_memalign;
	*free_hook     = counting_free;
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
	stats->alloc_count        = atomic_load_explicit (&alloc_count, memory_order_relaxed);
	stats->alloc_bytes        = atomic_load_explicit (&alloc_bytes, memory_order_relaxed);
	stats->free_count         = atomic_load_explicit (&free_count, memory_order_relaxed);
	stats->thread_alloc_count = atomic_load_explicit (&thread_alloc_count, memory_order_relaxed);
	stats->thread_alloc_bytes = atomic_load_explicit (&thread_alloc_bytes, memory_order_relaxed);
	stats->thread_free_count  = atomic_load_explicit (&thread_free_count, memory_order_relaxed);
}
