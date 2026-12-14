#include <cerrno>
#include <cstring>

#include <sys/stat.h>

#include <shared/log_types.hh>
#include <runtime-base/util.hh>

using namespace xamarin::android;

int
Util::create_directory (std::string_view const& pathname, mode_t mode)
{
	if (pathname.empty ()) {
		errno = EINVAL;
		return -1;
	}

	if (mode <= 0) {
	 	mode = Constants::DEFAULT_DIRECTORY_MODE;
	}

	size_t path_length = pathname.length ();
	size_t allocation_size = Helpers::add_with_overflow_check<size_t> (path_length, 1uz);
	char stack_buffer [Constants::SENSIBLE_PATH_MAX];
	char *path = stack_buffer;
	if (allocation_size > sizeof (stack_buffer)) {
		path = static_cast<char*> (std::malloc (allocation_size));
		abort_unless (path != nullptr, "Failed to allocate directory path");
	}
	memcpy (path, pathname.data (), path_length);
	path [path_length] = '\0';

	mode_t oldumask = umask (022);
	int ret = 0;

	for (char *d = path; *d != '\0'; d++) {
		if (*d != '/') {
			continue;
		}

		*d = '\0';
		int rv = *path == '\0' ? 0 : ::mkdir (path, mode);
		*d = '/';

		if (rv == -1 && errno != EEXIST) {
			ret = -1;
			break;
		}
	}

	if (ret == 0) {
		ret = ::mkdir (path, mode);
	}
	int saved_errno = errno;
	umask (oldumask);
	if (path != stack_buffer) {
		std::free (path);
	}
	errno = saved_errno;

	return ret;
}

void
Util::create_public_directory (const char *dir, size_t length)
{
	mode_t m = umask (0);
	int ret = create_directory ({ dir, length }, 0777);
	if (ret < 0) {
		if (errno == EEXIST) {
			// Try to change the mode, just in case
			chmod (dir, 0777);
		} else {
			log_warnf (LOG_DEFAULT, "Failed to create directory '%s'. %s", dir, ErrorMessage (errno).c_str ());
		}
	}
	umask (m);
}
