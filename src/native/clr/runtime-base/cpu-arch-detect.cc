#include <fcntl.h>
#include <unistd.h>

#include <cerrno>
#include <cstdio>
#include <cstring>

#include <shared/cpp-util.hh>
#include <shared/log_functions.hh>
#include <runtime-base/cpu-arch.hh>
#include <runtime-base/util.hh>

using namespace xamarin::android;

#if defined(__arm__)
static inline constexpr size_t BUF_SIZE = 512uz;

static int
find_in_maps (const char *str)
{
	abort_if_invalid_pointer_argument (str, "str");

	int fd = open ("/proc/self/maps", O_RDONLY);
	FILE *maps = fd == -1 ? nullptr : fdopen (fd, "r");
	char *line;
	char  buf [BUF_SIZE];

	if (!maps) {
		log_warnf (LOG_DEFAULT, "Failed to open /proc/self/maps for CPU detection: %s", ErrorMessage (errno).c_str ());
		if (fd != -1) {
			// `fdopen` failed, so we still own the file descriptor
			close (fd);
		}
		return -1;
	}

	int found = 0;
	while ((line = fgets (buf, BUF_SIZE, maps))) {
		if (strstr (line, str)) {
			found = 1;
			break;
		}
	}

	if (ferror (maps)) {
		log_warnf (LOG_DEFAULT, "Failed to read /proc/self/maps for CPU detection: %s", ErrorMessage (errno).c_str ());
		found = -1;
	}
	if (fclose (maps) != 0) {
		log_warnf (LOG_DEFAULT, "Failed to close /proc/self/maps after CPU detection: %s", ErrorMessage (errno).c_str ());
	}

	return found;
}

static int
detect_houdini ()
{
	return find_in_maps ("libhoudini");
}
#endif

namespace {
	[[gnu::always_inline]]
	bool is_64_bit ()
	{
		return sizeof (char*) == 8;
	}

	[[gnu::always_inline]]
	bool get_built_for_cpu_android ([[maybe_unused]] uint16_t &built_for_cpu)
	{
		bool found = true;
#if defined(__arm__)
		built_for_cpu = CPU_KIND_ARM;
#elif defined(__aarch64__)
		built_for_cpu = CPU_KIND_ARM64;
#elif defined(__x86_64__)
		built_for_cpu = CPU_KIND_X86_64;
#elif defined(__i386__)
		built_for_cpu = CPU_KIND_X86;
#elif defined(__mips__)
		built_for_cpu = CPU_KIND_MIPS;
#elif defined(__riscv)
		built_for_cpu = CPU_KIND_RISCV;
#else
		found = false;
#endif
		return found;
	}

	[[gnu::always_inline]]
	void get_built_for_cpu (uint16_t &built_for_cpu)
	{
		if (get_built_for_cpu_android (built_for_cpu)) {
			return;
		}

		built_for_cpu = CPU_KIND_UNKNOWN;
	}

	[[gnu::always_inline]]
	bool get_running_on_cpu_android ([[maybe_unused]] uint16_t &running_on_cpu)
	{
		bool found = true;
#if defined(__arm__)
		int houdini = detect_houdini ();
		if (houdini < 0) {
			Helpers::abort_application (LOG_DEFAULT, "Unable to determine the running CPU architecture");
		}
		if (houdini == 0) {
			running_on_cpu = CPU_KIND_ARM;
		} else {
			/* If houdini is mapped in we're running on x86 */
			running_on_cpu = CPU_KIND_X86;
		}
#elif defined(__aarch64__)
		running_on_cpu = CPU_KIND_ARM64;
#elif defined(__x86_64__)
		running_on_cpu = CPU_KIND_X86_64;
#elif defined(__i386__)
		running_on_cpu = is_64_bit () ? CPU_KIND_X86_64 : CPU_KIND_X86;
#elif defined(__mips__)
		running_on_cpu = CPU_KIND_MIPS;
#elif defined(__riscv)
		running_on_cpu = CPU_KIND_RISCV;
#else
		found = false;
#endif
		return found;
	}

	[[gnu::always_inline]]
	void get_running_on_cpu (uint16_t &running_on_cpu)
	{
		if (get_running_on_cpu_android (running_on_cpu)) {
			return;
		}

		running_on_cpu = CPU_KIND_UNKNOWN;
	}
}

void monodroid_detect_cpu_and_architecture (uint16_t &built_for_cpu, uint16_t &running_on_cpu, bool &is64bit)
{
	is64bit = is_64_bit ();
	get_built_for_cpu (built_for_cpu);
	get_running_on_cpu (running_on_cpu);
}
