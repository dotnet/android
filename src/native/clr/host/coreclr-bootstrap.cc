#include <runtime-base/coreclr-bootstrap.hh>

#include <cstddef>
#include <cstdlib>
#include <cstring>
#include <limits>
#include <new>
#include <source_location>

#include <host/host-environment-clr.hh>
#include <runtime-base/binary-blob-loader.hh>
#include <shared/helpers.hh>
#include <shared/log_functions.hh>

using namespace xamarin::android;

namespace
{
	constexpr uint32_t HOST_RUNTIME_PROPERTY_COUNT = 4;

	struct BootstrapHeader {
		uint32_t magic;
		uint16_t version;
		uint16_t flags;
		uint32_t size;
		uint32_t env_count;
		uint32_t sys_count;
		uint32_t prop_count;
		uint32_t dso_count;
		uint32_t shared_count;
		uint32_t preload_count;
		uint32_t preload_stride;
		uint32_t env_offset;
		uint32_t sys_offset;
		uint32_t prop_offset;
		uint32_t dso_offset;
		uint32_t preload_offset;
		uint32_t strings_offset;
		uint32_t strings_length;
		uint32_t package_naming_policy;
		uint32_t assembly_count;
		uint32_t bundled_name_width;
		uint32_t package_offset;
	};
	static_assert (sizeof (BootstrapHeader) == 84);
	static_assert (offsetof (BootstrapHeader, flags) == 6);
	static_assert (offsetof (BootstrapHeader, package_offset) == 80);

	[[noreturn]] void invalid (const char *reason) noexcept
	{
		Helpers::abort_applicationf (LOG_DEFAULT, std::source_location::current (), "Invalid CoreCLR bootstrap blob: %s", reason);
	}
}

auto CoreClrBootstrap::read (uint64_t offset) noexcept -> uint32_t
{
	if (offset > body_size || body_size - offset < sizeof (uint32_t)) {
		invalid ("read exceeds the body");
	}
	uint32_t value;
	std::memcpy (&value, body + offset, sizeof (value));
	return value;
}

auto CoreClrBootstrap::string (uint32_t offset, bool required, size_t *length) noexcept -> const char*
{
	if (offset == 0 && !required) {
		// The producer reserves the first byte of the string pool for empty values.
		offset = strings_start;
	}
	if (offset < strings_start || offset >= strings_end) {
		invalid ("string offset outside the string section");
	}
	const uint8_t *start = body + offset;
	const uint8_t *end = static_cast<const uint8_t*> (std::memchr (start, '\0', strings_end - offset));
	if (end == nullptr) {
		invalid ("unterminated string in the string section");
	}
	if (length != nullptr) {
		*length = static_cast<size_t>(end - start);
	}
	return reinterpret_cast<const char*> (start);
}

auto CoreClrBootstrap::pair (bool system, uint32_t index) noexcept -> AppEnvironmentVariable
{
	uint32_t count = system ? config.system_property_count : config.environment_variable_count;
	if (index >= count) {
		invalid ("property index out of range");
	}
	uint64_t offset = static_cast<uint64_t> (system ? sys_offset : env_offset) + static_cast<uint64_t> (index) * 8;
	return { read (offset), read (offset + 4) };
}

auto CoreClrBootstrap::preload_index (uint32_t index) noexcept -> uint32_t
{
	if (index >= preload_count) {
		invalid ("preload index out of range");
	}
	uint32_t entry = read (static_cast<uint64_t> (preload_offset) + static_cast<uint64_t> (index) * 4);
	if (entry >= config.number_of_dso_cache_entries) {
		invalid ("preload refers to a missing DSO");
	}
	return entry;
}

auto CoreClrBootstrap::lookup_system_property (const char *name, size_t &value_len) noexcept -> const char*
{
	value_len = 0;
	for (uint32_t i = 0; i < config.system_property_count; i++) {
		AppEnvironmentVariable entry = pair (true, i);
		if (std::strcmp (name, string (entry.name_index)) == 0) {
			return string (entry.value_index, false, &value_len);
		}
	}
	return nullptr;
}

void CoreClrBootstrap::setup_environment () noexcept
{
	if (config.environment_variable_count > 0) {
		log_debugf (LOG_DEFAULT, "Setting environment variables (%u)", config.environment_variable_count);
		for (uint32_t i = 0; i < config.environment_variable_count; i++) {
			AppEnvironmentVariable entry = pair (false, i);
			HostEnvironment::set_variable (string (entry.name_index), string (entry.value_index, false));
		}
	}

	if (config.system_property_count > 0) {
		log_debugf (LOG_DEFAULT, "Setting system properties (%u)", config.system_property_count);
		for (uint32_t i = 0; i < config.system_property_count; i++) {
			AppEnvironmentVariable entry = pair (true, i);
			HostEnvironment::set_system_property (string (entry.name_index), string (entry.value_index, false));
		}
	}
}

void CoreClrBootstrap::initialize () noexcept
{
	if (body != nullptr) {
		return;
	}
	BinaryBlobPayload bootstrap = BinaryBlobLoader::load ("coreclr_bootstrap");
	body = bootstrap.data;
	body_size = bootstrap.size;
	if (body_size < sizeof (BootstrapHeader)) {
		invalid ("body is shorter than the header");
	}
	BootstrapHeader header;
	std::memcpy (&header, body, sizeof (header));
	if (header.magic != 0x47464358 || header.version != 2 || header.size != body_size || header.flags > 3) {
		invalid ("unsupported header or version");
	}
	if (header.preload_offset > body_size || header.preload_count > (body_size - header.preload_offset) / sizeof (uint32_t)) {
		invalid ("preload table exceeds the body");
	}
	// Complete bounded groups let the uint32_t preload loop advance without wrapping.
	if (header.preload_stride == 0 || header.preload_count % header.preload_stride != 0) {
		invalid ("preload table contains incomplete alias groups");
	}
	if (header.strings_offset < sizeof (header) || header.strings_offset >= body_size ||
	    header.strings_length != body_size - header.strings_offset || body [header.strings_offset] != 0) {
		invalid ("invalid string section");
	}
	preload_count = header.preload_count;
	preload_stride = header.preload_stride;
	env_offset = header.env_offset;
	sys_offset = header.sys_offset;
	preload_offset = header.preload_offset;
	strings_start = header.strings_offset;
	strings_end = body_size;
	if (header.prop_count < HOST_RUNTIME_PROPERTY_COUNT || header.prop_count > std::numeric_limits<int>::max ()) {
		invalid ("runtime property count out of range");
	}
	auto table_fits = [] (uint32_t offset, uint32_t count, uint32_t entry_size) noexcept {
		return offset >= sizeof (BootstrapHeader) && offset <= strings_start &&
			count <= (strings_start - offset) / entry_size;
	};
	if (!table_fits (header.prop_offset, header.prop_count, 8) ||
	    !table_fits (header.dso_offset, header.dso_count, 16)) {
		invalid ("runtime property or DSO table exceeds the body");
	}
	config = {
		.ignore_split_configs = (header.flags & 1) != 0,
		.number_of_runtime_properties = header.prop_count,
		.package_naming_policy = header.package_naming_policy,
		.environment_variable_count = header.env_count,
		.system_property_count = header.sys_count,
		.number_of_assemblies_in_apk = header.assembly_count,
		.bundled_assembly_name_width = header.bundled_name_width,
		.number_of_dso_cache_entries = header.dso_count,
		.number_of_shared_libraries = header.shared_count,
		.android_package_name = string (header.package_offset),
		.have_assembly_store = (header.flags & 2) != 0,
	};

	size_t dso_cache_size = Helpers::multiply_with_overflow_check<size_t> (header.dso_count, sizeof (DSOCacheEntry));
	dso_cache = static_cast<DSOCacheEntry*> (std::malloc (dso_cache_size));
	if (header.dso_count != 0 && dso_cache == nullptr) {
		invalid ("out of memory allocating DSO cache");
	}
	for (uint32_t i = 0; i < header.dso_count; i++) {
		uint64_t offset = static_cast<uint64_t> (header.dso_offset) + static_cast<uint64_t> (i) * 16;
		uint32_t hash = read (offset);
		uint32_t flags = read (offset + 4);
		uint32_t name = read (offset + 8);
		uint32_t alias = read (offset + 12);
		new (&dso_cache [i]) DSOCacheEntry { hash, (flags & 0xff) != 0, (flags & 0xff00) != 0, name, alias, nullptr };
	}
	property_names = static_cast<const char**> (std::calloc (header.prop_count, sizeof (const char*)));
	property_values = static_cast<char**> (std::calloc (header.prop_count, sizeof (char*)));
	if (property_names == nullptr || property_values == nullptr) {
		invalid ("out of memory allocating runtime properties");
	}
	for (uint32_t i = 0; i < header.prop_count; i++) {
		uint64_t offset = static_cast<uint64_t> (header.prop_offset) + static_cast<uint64_t> (i) * 8;
		property_names [i] = string (read (offset));
		uint32_t value = read (offset + 4);
		if (i >= HOST_RUNTIME_PROPERTY_COUNT) {
			property_values [i] = const_cast<char*> (string (value, false));
		}
	}
}
