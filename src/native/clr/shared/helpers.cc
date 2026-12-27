#include <cstdarg>
#include <cstdio>
#include <cstring>
#include <android/set_abort_message.h>

#include <shared/helpers.hh>
#include <shared/log_functions.hh>

using namespace xamarin::android;

[[noreturn]] void
Helpers::abort_applicationf (LogCategories category, std::source_location sloc, const char *format, ...) noexcept
{
	if (format == nullptr) [[unlikely]] {
		abort_application (category, "<null>", true, sloc);
	}

	char *message = nullptr;
	va_list args;
	va_start (args, format);
	int ret = vasprintf (&message, format, args);
	va_end (args);

	abort_application (category, ret < 0 ? format : message, true, sloc);
}

[[noreturn]] void
Helpers::abort_application (LogCategories category, const char *message, bool log_location, std::source_location sloc) noexcept
{
	// Log it, but also...
	log_write (category, LogLevel::Fatal, message);

	// ...let android include it in the tombstone, debuggerd output, stack trace etc
	android_set_abort_message (message);

	if (log_location) {
		// We don't want to log the full path, just the file name.  libc++ uses full file path here.
		const char *file_name = sloc.file_name ();
		const char *last_path_sep = strrchr (file_name, '/');

		if (last_path_sep == nullptr) [[unlikely]] {
			// In case we were built on Windows
			last_path_sep = strrchr (file_name, '\\');
		}

		if (last_path_sep != nullptr) [[likely]] {
			last_path_sep++;
			if (*last_path_sep != '\0') [[unlikely]] {
				file_name = last_path_sep;
			}
		}

		log_writef (
			category,
			LogLevel::Fatal,
			"Abort at %s:%u:%u ('%s')",
			file_name,
			sloc.line (),
			sloc.column (),
			sloc.function_name ()
		);
	}
	std::abort ();
}
