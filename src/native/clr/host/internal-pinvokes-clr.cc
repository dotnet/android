#include <host/gc-bridge.hh>
#include <host/host.hh>
#include <host/os-bridge.hh>
#include <host/typemap.hh>
#include <runtime-base/android-system.hh>
#include <runtime-base/cpu-arch.hh>
#include <runtime-base/internal-pinvokes.hh>
#include <runtime-base/jni-remapping.hh>

using namespace xamarin::android;

const char* clr_typemap_managed_to_java (
	const char *typeName,
	[[maybe_unused]] const char *assemblyFullName,
	[[maybe_unused]] const uint8_t *mvid
) noexcept
{
#if defined(RELEASE)
	return TypeMapper::managed_to_java (typeName, mvid);
#else
	return TypeMapper::managed_to_java (typeName, assemblyFullName);
#endif
}

bool clr_typemap_java_to_managed (const char *java_type_name, char const** assembly_name, uint32_t *managed_type_token_id) noexcept
{
	return TypeMapper::java_to_managed (java_type_name, assembly_name, managed_type_token_id);
}

const char*
_monodroid_lookup_replacement_type (const char *jniSimpleReference)
{
	return JniRemapping::lookup_replacement_type (jniSimpleReference);
}

const JniRemappingReplacementMethod*
_monodroid_lookup_replacement_method_info (const char *jniSourceType, const char *jniMethodName, const char *jniMethodSignature)
{
	return JniRemapping::lookup_replacement_method_info (jniSourceType, jniMethodName, jniMethodSignature);
}

const char*
_monodroid_lookup_reverse_type (const char *jniSimpleReference)
{
	return JniRemapping::lookup_reverse_type (jniSimpleReference);
}

const JniRemappingReplacementField*
_monodroid_lookup_replacement_field_info (const char *jniSourceType, const char *jniFieldName, const char *jniFieldSignature)
{
	return JniRemapping::lookup_replacement_field_info (jniSourceType, jniFieldName, jniFieldSignature);
}

managed_timing_sequence* monodroid_timing_start (const char *message)
{
	if (!FastTiming::enabled ()) [[likely]] {
		return nullptr;
	}

	managed_timing_sequence *ret = Host::get_timing ().get_available_sequence ();
	if (message != nullptr) {
		log_write (LOG_TIMING, LogLevel::Info, message);
	}
	ret->start = FastTiming::get_time ();
	return ret;
}

void monodroid_timing_stop (managed_timing_sequence *sequence, const char *message)
{
	constexpr std::string_view DEFAULT_MESSAGE { "Managed Timing" };
	if (sequence == nullptr) {
		return;
	}

	sequence->end = FastTiming::get_time ();
	Timing::info (sequence, message == nullptr ? DEFAULT_MESSAGE.data () : message);
	Host::get_timing ().release_sequence (sequence);
}
