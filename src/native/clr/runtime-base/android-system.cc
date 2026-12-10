#include <cctype>
#include <cstdint>
#include <limits>
#include <new>
#include <string_view>

#include <unistd.h>

#include <constants.hh>
#include <xamarin-app.hh>
#include <host/host-environment-clr.hh>
#include <runtime-base/android-system.hh>
#include <runtime-base/coreclr-bootstrap.hh>
#include <runtime-base/cpu-arch.hh>
#include <runtime-base/dso-loader.hh>
#include <runtime-base/util.hh>

using namespace xamarin::android;

using std::operator""sv;

namespace {

struct FreeBuffer {
	char *value;
	~FreeBuffer () { std::free (value); }
};

} // namespace

#if defined(DEBUG)
auto
AndroidSystem::find_bundled_property (const char *name) noexcept -> BundledProperty*
{
	for (BundledProperty *p = bundled_properties; p != nullptr; p = p->next) {
		if (strcmp (name, p->name) == 0) {
			return p;
		}
	}

	return nullptr;
}

[[gnu::always_inline]]
void
AndroidSystem::add_system_property (std::string_view const& name, std::string_view const& value) noexcept
{
	if (name.empty ()) {
		log_warnf (LOG_DEFAULT, "Attempt to add a bundled system property without a valid name");
		return;
	}

	char *new_value = Util::duplicate_string (value);

	// Setting the same property again replaces its value, the name is kept.
	BundledProperty *p = find_bundled_property (name.data ());
	if (p != nullptr) {
		std::free (p->value);
		p->value = new_value;
		p->value_len = value.length ();
		return;
	}

	// The name is stored right after the structure, so that a single allocation covers both.
	// Bundled properties are never removed, they live for as long as the process does.
	size_t name_capacity = Helpers::add_with_overflow_check<size_t> (name.length (), 1uz);
	size_t alloc_size = Helpers::add_with_overflow_check<size_t> (sizeof (BundledProperty), name_capacity);
	p = static_cast<BundledProperty*> (std::malloc (alloc_size));
	if (p == nullptr) [[unlikely]] {
		Helpers::abort_application (LOG_DEFAULT, "Unable to allocate memory for a bundled system property");
	}

	p->name = reinterpret_cast<char*>(p) + sizeof (BundledProperty);
	memcpy (p->name, name.data (), name.length ());
	p->name [name.length ()] = '\0';
	p->value = new_value;
	p->value_len = value.length ();
	p->next = bundled_properties;
	bundled_properties = p;
}

void
AndroidSystem::setup_environment (std::string_view const& name, std::string_view const& value) noexcept
{
	// Both views come from NUL-terminated fields validated by the override-file parser.
	if (name.empty ()) {
		return;
	}

	if (std::isupper (static_cast<unsigned char>(name [0])) || name [0] == '_') {
		if (setenv (name.data (), value.data (), 1) < 0) {
			log_warnf (LOG_DEFAULT, "(Debug) Failed to set environment variable: %s", ErrorMessage (errno).c_str ());
		}
		return;
	}

	add_system_property (name, value);
}

void
AndroidSystem::setup_environment_from_override_file (const char *path) noexcept
{
	using read_count_type = size_t;

	struct stat sbuf;
	if (::stat (path, &sbuf) < 0) {
		log_warnf (LOG_DEFAULT, "Failed to stat the environment override file %s: %s", path, ErrorMessage (errno).c_str ());
		return;
	}

	int fd = open (path, O_RDONLY);
	if (fd < 0) {
		log_warnf (LOG_DEFAULT, "Failed to open the environment override file %s: %s", path, ErrorMessage (errno).c_str ());
		return;
	}

	if (sbuf.st_size < 0 || static_cast<uintmax_t>(sbuf.st_size) > static_cast<uintmax_t>(std::numeric_limits<size_t>::max ())) {
		log_warnf (LOG_DEFAULT, "Failed to read the environment override file %s: invalid file size", path);
		if (close (fd) < 0) {
			log_warnf (LOG_DEFAULT, "Failed to close the environment override file %s: %s", path, ErrorMessage (errno).c_str ());
		}
		return;
	}

	auto file_size = static_cast<size_t>(sbuf.st_size);
	if (file_size == 0) {
		log_warnf (LOG_DEFAULT, "Failed to read the environment override file %s: file is empty", path);
		if (close (fd) < 0) {
			log_warnf (LOG_DEFAULT, "Failed to close the environment override file %s: %s", path, ErrorMessage (errno).c_str ());
		}
		return;
	}

	size_t   nread = 0uz;
	ssize_t  r = 0;
	int      read_errno = 0;
	char    *buf = static_cast<char*> (std::malloc (file_size));
	if (buf == nullptr) [[unlikely]] {
		Helpers::abort_application (LOG_DEFAULT, "Unable to allocate memory for the environment override file");
	}
	FreeBuffer buffer_owner { buf };

	while (nread < file_size) {
		auto read_count = static_cast<read_count_type>(file_size - nread);
		if (read_count > static_cast<read_count_type>(std::numeric_limits<ssize_t>::max ())) {
			read_count = static_cast<read_count_type>(std::numeric_limits<ssize_t>::max ());
		}

		r = read (fd, buf + nread, read_count);
		if (r > 0) {
			nread += static_cast<size_t>(r);
			continue;
		}

		if (r < 0 && errno == EINTR) {
			continue;
		}

		if (r < 0) {
			read_errno = errno;
		}
		break;
	}

	if (close (fd) < 0) {
		log_warnf (LOG_DEFAULT, "Failed to close the environment override file %s: %s", path, ErrorMessage (errno).c_str ());
	}

	if (read_errno != 0) {
		log_warnf (LOG_DEFAULT, "Failed to read the environment override file %s: %s", path, ErrorMessage (read_errno).c_str ());
		return;
	}

	if (nread == 0) {
		log_warnf (LOG_DEFAULT, "Failed to read the environment override file %s: unexpected end of file", path);
		return;
	}

	// The file format is as follows (no newlines are used, this is just for illustration
	// purposes, comments aren't part of the file either):
	//
	// # 10 ASCII characters formattted as a C++ hexadecimal number terminated with NUL: name
	// # width (including the terminating NUL)
	// 0x00000000\0
	//
	// # 10 ASCII characters formattted as a C++ hexadecimal number terminated with NUL: value
	// # width (including the terminating NUL)
	// 0x00000000\0
	//
	// # Variable name, terminated with NUL and padded to [name width] with NUL characters
	// name\0
	//
	// # Variable value, terminated with NUL and padded to [value width] with NUL characters
	// value\0
	if (nread < Constants::OVERRIDE_ENVIRONMENT_FILE_HEADER_SIZE) {
		log_warnf (LOG_DEFAULT, "Invalid format of the environment override file %s: malformatted header", path);
		return;
	}

	static constexpr size_t header_field_size = Constants::OVERRIDE_ENVIRONMENT_FILE_HEADER_SIZE / 2uz;
	static constexpr size_t header_value_size = header_field_size - 1uz;
	auto is_valid_width_field = [] (const char *field) noexcept -> bool {
		if (field [0] != '0' || (field [1] != 'x' && field [1] != 'X') || field [header_value_size] != '\0') {
			return false;
		}

		for (size_t i = 2uz; i < header_value_size; ++i) {
			char c = field [i];
			if (!((c >= '0' && c <= '9') ||
			      (c >= 'a' && c <= 'f') ||
			      (c >= 'A' && c <= 'F'))) {
				return false;
			}
		}

		return true;
	};

	char name_width_field [header_field_size];
	memcpy (name_width_field, buf, header_field_size);
	if (!is_valid_width_field (name_width_field)) {
		log_warnf (LOG_DEFAULT, "Malformed header of the environment override file %s: name width has invalid format", path);
		return;
	}

	char value_width_field [header_field_size];
	memcpy (value_width_field, buf + header_field_size, header_field_size);
	if (!is_valid_width_field (value_width_field)) {
		log_warnf (LOG_DEFAULT, "Malformed header of the environment override file %s: value width has invalid format", path);
		return;
	}

	char *endptr;
	errno = 0;
	unsigned long name_width_raw = strtoul (name_width_field, &endptr, 16);
	if (errno == ERANGE || endptr != name_width_field + header_value_size) {
		log_warnf (LOG_DEFAULT, "Malformed header of the environment override file %s: name width has invalid format", path);
		return;
	}

	errno = 0;
	unsigned long value_width_raw = strtoul (value_width_field, &endptr, 16);
	if (errno == ERANGE || endptr != value_width_field + header_value_size) {
		log_warnf (LOG_DEFAULT, "Malformed header of the environment override file %s: value width has invalid format", path);
		return;
	}

	if (name_width_raw == 0 || value_width_raw == 0 ||
	    static_cast<uintmax_t>(name_width_raw) > static_cast<uintmax_t>(std::numeric_limits<size_t>::max ()) ||
	    static_cast<uintmax_t>(value_width_raw) > static_cast<uintmax_t>(std::numeric_limits<size_t>::max ())) {
		log_warnf (LOG_DEFAULT, "Malformed environment override file %s: invalid data size", path);
		return;
	}

	size_t name_width = static_cast<size_t>(name_width_raw);
	size_t value_width = static_cast<size_t>(value_width_raw);
	if (name_width > std::numeric_limits<size_t>::max () - value_width) {
		log_warnf (LOG_DEFAULT, "Malformed environment override file %s: invalid data size", path);
		return;
	}

	size_t data_width = name_width + value_width;
	size_t data_size = nread - Constants::OVERRIDE_ENVIRONMENT_FILE_HEADER_SIZE;
	if (data_width > data_size || data_size % data_width != 0) {
		log_warnf (LOG_DEFAULT, "Malformed environment override file %s: invalid data size", path);
		return;
	}

	char *name = buf + Constants::OVERRIDE_ENVIRONMENT_FILE_HEADER_SIZE;
	while (data_size > 0) {
		if (*name == '\0') {
			log_warnf (LOG_DEFAULT, "Malformed environment override file %s: name at offset %td is empty", path, name - buf);
			return;
		}

		char *value = name + name_width;
		const char *name_end = static_cast<const char*> (memchr (name, '\0', name_width));
		if (name_end == nullptr) {
			log_warnf (LOG_DEFAULT, "Malformed environment override file %s: name at offset %td is not NUL-terminated", path, name - buf);
			return;
		}
		const char *value_end = static_cast<const char*> (memchr (value, '\0', value_width));
		if (value_end == nullptr) {
			log_warnf (LOG_DEFAULT, "Malformed environment override file %s: value at offset %td is not NUL-terminated", path, value - buf);
			return;
		}

		log_debugf (LOG_DEFAULT, "Setting environment variable from the override file %s: '%s' = '%s'", path, name, value);
		setup_environment (
			{ name, static_cast<size_t>(name_end - name) },
			{ value, static_cast<size_t>(value_end - value) }
		);
		name += data_width;
		data_size -= data_width;
	}
}
#endif

[[gnu::always_inline]]
void
AndroidSystem::add_apk_libdir (std::string_view const& apk, size_t &index, std::string_view const& abi) noexcept
{
	abort_unless (index < app_lib_directories.size (), "Index out of range");
	static constexpr std::string_view lib_prefix { "!/lib/" };

	size_t dir_length = Helpers::add_with_overflow_check<size_t> (apk.length (), lib_prefix.length ());
	dir_length = Helpers::add_with_overflow_check<size_t> (dir_length, abi.length ());
	size_t capacity = Helpers::add_with_overflow_check<size_t> (dir_length, 1uz);

	// The directory is used for as long as the process lives, it is never freed.
	char *dir = static_cast<char*> (std::malloc (capacity));
	if (dir == nullptr) [[unlikely]] {
		Helpers::abort_application (LOG_ASSEMBLY, "Unable to allocate memory for an application library directory");
	}

	ssize_t result = Util::format_concatenated (dir, capacity, { apk, lib_prefix, abi });
	abort_unless (result >= 0 && static_cast<size_t>(result) == dir_length, "Failed to format the application library directory path");

	app_lib_directories [index] = { dir, dir_length };
	log_debugf (LOG_ASSEMBLY, "Added APK DSO lookup location: %s", dir);
	index++;
}

[[gnu::always_inline]]
void
AndroidSystem::setup_apk_directories (unsigned short running_on_cpu, jstring_array_wrapper &runtimeApks, bool have_split_apks) noexcept
{
	std::string_view const& abi = android_abi_names [running_on_cpu];
	size_t number_of_added_directories = 0uz;

	std::string_view base_apk;
	for (size_t i = 0uz; i < runtimeApks.get_length (); ++i) {
		jstring_wrapper &e = runtimeApks [i];
		std::string_view apk = e.get_string_view ();
		if (apk.data () == nullptr) {
			abort_unless (have_split_apks, "APK path must not be null");
			continue;
		}

		if (have_split_apks) {
			if (apk.ends_with (Constants::split_config_abi_apk_name)) {
				add_apk_libdir (apk, number_of_added_directories, abi);
				break;
			} else if (base_apk.data () == nullptr && apk.ends_with (Constants::base_apk_name)) {
				base_apk = apk;
			}
		} else {
			add_apk_libdir (apk, number_of_added_directories, abi);
		}
	}

	// This apparently can happen now... It seems that sometimes (when and why? No idea) when AAB format is used, bundletool
	// won't put the native libraries in a separate split config file, but it will instead put **all** of the ABIs
	// in base.apk
	if (have_split_apks && number_of_added_directories == 0 && base_apk.data () != nullptr) {
		add_apk_libdir (base_apk, number_of_added_directories, abi);
	}

	log_debugf (LOG_DEFAULT, "Number of added dirs: %zu", number_of_added_directories);
	if (app_lib_directories.size () == number_of_added_directories) [[likely]] {
		return;
	}

	abort_unless (number_of_added_directories > 0, "At least a single application lib directory must be added");
	app_lib_directories = app_lib_directories.subspan (0, number_of_added_directories);
}

void
AndroidSystem::setup_app_library_directories (jstring_array_wrapper& runtimeApks, jstring_array_wrapper& appDirs, bool have_split_apks) noexcept
{
	if (!is_embedded_dso_mode_enabled ()) {
		log_debugf (LOG_DEFAULT, "Setting up for DSO lookup in app data directories");

		app_lib_directories = std::span<std::string_view> (single_app_lib_directory);
		std::string_view directory = appDirs[Constants::APP_DIRS_DATA_DIR_INDEX].get_string_view ();
		app_lib_directories [0] = { Util::duplicate_string (directory), directory.length () };
		log_debugf (LOG_ASSEMBLY, "Added filesystem DSO lookup location: %s", app_lib_directories [0].data ());
		return;
	}

	log_debugf (LOG_DEFAULT, "Setting up for DSO lookup directly in the APK");
	if (have_split_apks) {
		// If split apks are used, then we will have just a single app library directory. Don't allocate any memory
		// dynamically in this case
		AndroidSystem::app_lib_directories = std::span<std::string_view> (single_app_lib_directory);
	} else {
		size_t app_lib_directories_size = runtimeApks.get_length ();
		if (app_lib_directories_size == 0uz) [[unlikely]] {
			// `malloc (0)` is allowed to return `nullptr`, which we would misreport as an allocation
			// failure. There is nothing to allocate anyway - `setup_apk_directories ()` below aborts
			// with a more accurate message when no directory ends up being added.
			AndroidSystem::app_lib_directories = std::span<std::string_view> ();
		} else {
			size_t alloc_size = Helpers::multiply_with_overflow_check<size_t> (app_lib_directories_size, sizeof (std::string_view));
			auto directories = static_cast<std::string_view*> (std::malloc (alloc_size));
			if (directories == nullptr) [[unlikely]] {
				Helpers::abort_application (LOG_ASSEMBLY, "Unable to allocate memory for the application library directories");
			}
			for (size_t i = 0; i < app_lib_directories_size; i++) {
				new (&directories [i]) std::string_view {};
			}
			AndroidSystem::app_lib_directories = std::span<std::string_view> (directories, app_lib_directories_size);
		}
	}

	uint16_t built_for_cpu = 0, running_on_cpu = 0;
	bool is64bit = false;
	monodroid_detect_cpu_and_architecture (built_for_cpu, running_on_cpu, is64bit);
	setup_apk_directories (running_on_cpu, runtimeApks, have_split_apks);
}

void
AndroidSystem::setup_environment () noexcept
{
	CoreClrBootstrap::setup_environment ();

#if defined(DEBUG)
	log_debugf (LOG_DEFAULT, "Loading environment from the override directory.");

	char stack_buffer [Util::LocalPathBufferSize];
	char *env_override_file = Util::join_paths (stack_buffer, sizeof (stack_buffer), get_primary_override_dir_view (), Constants::OVERRIDE_ENVIRONMENT_FILE_NAME);

	if (Util::file_exists (env_override_file)) {
		log_debugf (LOG_DEFAULT, "Loading %s", env_override_file);
		setup_environment_from_override_file (env_override_file);
	}
	if (env_override_file != stack_buffer) {
		std::free (env_override_file);
	}
#endif // def DEBUG
}

void
AndroidSystem::detect_embedded_dso_mode (jstring_array_wrapper& appDirs) noexcept
{
	// appDirs[Constants::APP_DIRS_DATA_DIR_INDEX] points to the native library directory
	std::string_view app_data_dir = appDirs[Constants::APP_DIRS_DATA_DIR_INDEX].get_string_view ();
	abort_unless (app_data_dir.data () != nullptr, "Application data directory must not be null");
	char stack_buffer [Util::LocalPathBufferSize];
	char *runtime_library_path = Util::join_paths (stack_buffer, sizeof (stack_buffer), app_data_dir, "libdotnet-android.so"sv);

	log_debugf (LOG_ASSEMBLY, "Checking if libdotnet-android was unpacked to %s", runtime_library_path);
	if (!Util::file_exists (runtime_library_path)) {
		log_debugf (LOG_ASSEMBLY, "%s not found, assuming application/android:extractNativeLibs == false", runtime_library_path);
		set_embedded_dso_mode_enabled (true);
	} else {
		log_debugf (LOG_ASSEMBLY, "Native libs extracted to %s, assuming application/android:extractNativeLibs == true", app_data_dir.data ());
		set_embedded_dso_mode_enabled (false);
		native_libraries_dir = { Util::duplicate_string (app_data_dir), app_data_dir.length () };
	}
	if (runtime_library_path != stack_buffer) {
		std::free (runtime_library_path);
	}
}

auto
AndroidSystem::lookup_system_property (const char *name, size_t &value_len) noexcept -> const char*
{
	value_len = 0;
#if defined (DEBUG)
	BundledProperty *p = find_bundled_property (name);
	if (p != nullptr) {
		value_len = p->value_len;
		return p->value;
	}
#endif // DEBUG

	return CoreClrBootstrap::lookup_system_property (name, value_len);
}

auto AndroidSystem::format_full_dso_path (std::string_view const& base_dir, std::string_view const& dso_path, char *buffer, size_t buffer_size) noexcept -> ssize_t
{
	bool is_rooted = Util::is_path_rooted (dso_path);
	size_t base_dir_length = base_dir.length ();
	bool prepend_base_dir = base_dir_length > 0 && !is_rooted;
	bool add_lib_prefix = prepend_base_dir && !Util::path_has_directory_components (dso_path);
	size_t dso_name_length = Util::get_dso_name_length (dso_path, add_lib_prefix);
	size_t path_length = dso_name_length;
	if (prepend_base_dir) {
		path_length = Helpers::add_with_overflow_check<size_t> (base_dir_length, dso_name_length);
		path_length = Helpers::add_with_overflow_check<size_t> (path_length, 1uz);
	}

	size_t required_capacity = Helpers::add_with_overflow_check<size_t> (path_length, 1uz);
	abort_unless (required_capacity <= static_cast<size_t>(std::numeric_limits<ssize_t>::max ()), "Full DSO path is too long");
	if (buffer == nullptr || buffer_size < required_capacity) {
		return -static_cast<ssize_t>(required_capacity);
	}

	char *destination = buffer;
	if (prepend_base_dir) {
		memcpy (destination, base_dir.data (), base_dir_length);
		destination += base_dir_length;
		*destination++ = Constants::DIR_SEP [0];
	}

	ssize_t result = Util::format_dso_name (dso_path, add_lib_prefix, destination, buffer_size - static_cast<size_t>(destination - buffer));
	abort_unless (result >= 0, "Failed to format DSO name using the required capacity");
	return static_cast<ssize_t>(path_length);
}

template<class TContainer> [[gnu::always_inline]]
auto AndroidSystem::load_dso_from_specified_dirs (TContainer directories, std::string_view const& dso_name, int dl_flags, bool is_jni) noexcept -> void*
{
	if (dso_name.empty ()) {
		return nullptr;
	}

	for (std::string_view const& dir : directories) {
		char stack_buffer [Util::LocalPathBufferSize];
		size_t path_length = 0uz;
		char *full_path = get_full_dso_path (dir, dso_name, stack_buffer, sizeof (stack_buffer), path_length);

		std::string_view full_path_view { full_path, path_length };
		void *handle = DsoLoader::load (full_path_view, dl_flags, is_jni);
		if (full_path != stack_buffer) {
			std::free (full_path);
		}
		if (handle != nullptr) {
			return handle;
		}
	}

	return nullptr;
}

auto AndroidSystem::load_dso_from_app_lib_dirs (std::string_view const& name, int dl_flags, bool is_jni) noexcept -> void*
{
	return load_dso_from_specified_dirs (app_lib_directories, name, dl_flags, is_jni);
}

auto AndroidSystem::load_dso_from_override_dirs (std::string_view const& name, int dl_flags, bool is_jni) noexcept -> void*
{
	if constexpr (Constants::is_release_build) {
		return nullptr;
	} else {
		return load_dso_from_specified_dirs (std::span<std::string_view> { AndroidSystem::override_dirs }, name, dl_flags, is_jni);
	}
}

[[gnu::flatten]]
auto AndroidSystem::load_dso_from_any_directories (std::string_view const& name, int dl_flags, bool is_jni) noexcept -> void*
{
	void *handle = load_dso_from_override_dirs (name, dl_flags, is_jni);
	if (handle == nullptr) {
		handle = load_dso_from_app_lib_dirs (name, dl_flags, is_jni);
	}
	return handle;
}
