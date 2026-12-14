#include <cstdarg>
#include <cstdio>
#include <cstdlib>
#include <fstream>
#include <iterator>
#include <vector>

#include <runtime-base/binary-blob-loader.hh>
#include <runtime-base/coreclr-bootstrap.hh>
#include <shared/helpers.hh>
#include <shared/log_functions.hh>

using namespace xamarin::android;

namespace {
	std::vector<uint8_t> bootstrap;
}

auto BinaryBlobLoader::load (const char*) noexcept -> BinaryBlobPayload
{
	return { bootstrap.data (), static_cast<uint32_t>(bootstrap.size ()) };
}

void Helpers::abort_application (LogCategories, const char *message, bool, std::source_location) noexcept
{
	std::fprintf (stderr, "%s\n", message);
	std::exit (EXIT_FAILURE);
}

void Helpers::abort_applicationf (LogCategories, std::source_location, const char *format, ...) noexcept
{
	va_list args;
	va_start (args, format);
	std::vfprintf (stderr, format, args);
	va_end (args);
	std::fputc ('\n', stderr);
	std::exit (EXIT_FAILURE);
}

void xamarin::android::log_debugf (LogCategories, const char*, ...) noexcept {}

int main (int argc, char **argv)
{
	if (argc != 3) {
		Helpers::abort_application ("Expected a bootstrap body and property name");
	}

	std::ifstream input (argv [1], std::ios::binary);
	if (!input) {
		Helpers::abort_application ("Unable to open the bootstrap body");
	}
	bootstrap.assign (std::istreambuf_iterator<char> (input), std::istreambuf_iterator<char> ());
	CoreClrBootstrap::initialize ();

	size_t length = 0;
	const char *value = CoreClrBootstrap::lookup_system_property (argv [2], length);
	if (value == nullptr) {
		Helpers::abort_application ("Property was not found");
	}
	if (std::fwrite (value, 1, length, stdout) != length) {
		Helpers::abort_application ("Unable to write the property");
	}
	return EXIT_SUCCESS;
}
