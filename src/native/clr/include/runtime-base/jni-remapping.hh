#pragma once

// Defined in xamarin-app.hh, which is not included here so that hosts with their own
// application config definitions (NativeAOT) can use this header.
struct JniRemappingReplacementMethod;
struct JniRemappingReplacementField;

namespace xamarin::android
{
	class JniRemapping final
	{
	public:
		static auto is_in_use () noexcept -> bool;
		static auto lookup_replacement_type (const char *jniSimpleReference) noexcept -> const char*;
		static auto lookup_reverse_type (const char *jniSimpleReference) noexcept -> const char*;
		static auto lookup_replacement_method_info (const char *jniSourceType, const char *jniMethodName, const char *jniMethodSignature) noexcept -> const JniRemappingReplacementMethod*;
		static auto lookup_replacement_field_info (const char *jniSourceType, const char *jniFieldName, const char *jniFieldSignature) noexcept -> const JniRemappingReplacementField*;
	};
}
