#include <algorithm>
#include <cstring>

#include <runtime-base/jni-remapping.hh>

#include "xamarin-app.hh"

using namespace xamarin::android;

namespace {
	// The build emits every table sorted by the raw UTF-8 bytes of its `name` (shorter prefix
	// first), see JniRemappingNativeCodeGenerator.CompareUtf8, so that we can binary search here.
	[[gnu::always_inline]]
	auto compare (JniRemappingString const& left, const char *right, size_t right_len) noexcept -> int
	{
		size_t left_len = left.length;
		size_t min_len = std::min (left_len, right_len);
		int ret = min_len == 0 ? 0 : memcmp (left.str, right, min_len);
		if (ret != 0) {
			return ret;
		}

		if (left_len == right_len) {
			return 0;
		}

		return left_len < right_len ? -1 : 1;
	}

	[[gnu::always_inline]]
	auto equal (JniRemappingString const& left, const char *right, size_t right_len) noexcept -> bool
	{
		return left.length == static_cast<uint32_t>(right_len) && (right_len == 0 || memcmp (left.str, right, right_len) == 0);
	}

	template<typename TEntry>
	auto find_first (const TEntry *entries, uint32_t count, const char *name, size_t name_len) noexcept -> const TEntry*
	{
		if (entries == nullptr || count == 0) {
			return nullptr;
		}

		const TEntry *end = entries + count;
		const TEntry *entry = std::lower_bound (
			entries,
			end,
			name,
			[name_len] (TEntry const& e, const char *key) -> bool {
				return compare (e.name, key, name_len) < 0;
			}
		);

		if (entry == end || !equal (entry->name, name, name_len)) {
			return nullptr;
		}

		return entry;
	}

	auto lookup_type (const JniRemappingTypeReplacementEntry *entries, uint32_t count, const char *jniSimpleReference) noexcept -> const char*
	{
		if (count == 0 || jniSimpleReference == nullptr || *jniSimpleReference == '\0') {
			return nullptr;
		}

		const JniRemappingTypeReplacementEntry *entry = find_first (entries, count, jniSimpleReference, strlen (jniSimpleReference));
		return entry == nullptr ? nullptr : entry->replacement;
	}
}

auto JniRemapping::is_in_use () noexcept -> bool
{
	return
		jni_remapping_data.type_replacement_count > 0 ||
		jni_remapping_data.reverse_type_replacement_count > 0 ||
		jni_remapping_data.method_replacement_index_count > 0 ||
		jni_remapping_data.field_replacement_index_count > 0;
}

auto JniRemapping::lookup_replacement_type (const char *jniSimpleReference) noexcept -> const char*
{
	return lookup_type (jni_remapping_data.type_replacements, jni_remapping_data.type_replacement_count, jniSimpleReference);
}

auto JniRemapping::lookup_reverse_type (const char *jniSimpleReference) noexcept -> const char*
{
	return lookup_type (jni_remapping_data.reverse_type_replacements, jni_remapping_data.reverse_type_replacement_count, jniSimpleReference);
}

auto JniRemapping::lookup_replacement_method_info (const char *jniSourceType, const char *jniMethodName, const char *jniMethodSignature) noexcept -> const JniRemappingReplacementMethod*
{
	if (jni_remapping_data.method_replacement_index_count == 0 ||
	    jniSourceType == nullptr || *jniSourceType == '\0' ||
	    jniMethodName == nullptr || *jniMethodName == '\0') {
		return nullptr;
	}

	const JniRemappingIndexTypeEntry *type = find_first (
		jni_remapping_data.method_replacement_index,
		jni_remapping_data.method_replacement_index_count,
		jniSourceType,
		strlen (jniSourceType)
	);
	if (type == nullptr || type->method_count == 0 || type->methods == nullptr) {
		return nullptr;
	}

	size_t method_name_len = strlen (jniMethodName);
	const JniRemappingIndexMethodEntry *first = find_first (type->methods, type->method_count, jniMethodName, method_name_len);
	if (first == nullptr) {
		return nullptr;
	}

	const JniRemappingIndexMethodEntry *end = type->methods + type->method_count;
	const JniRemappingIndexMethodEntry *last = first + 1;
	while (last != end && equal (last->name, jniMethodName, method_name_len)) {
		last++;
	}

	size_t signature_len = jniMethodSignature == nullptr ? static_cast<size_t>(0) : strlen (jniMethodSignature);
	if (signature_len > 0) {
		for (const JniRemappingIndexMethodEntry *entry = first; entry != last; entry++) {
			if (entry->signature.length != 0 && equal (entry->signature, jniMethodSignature, signature_len)) {
				return &entry->replacement;
			}
		}

		// Entries may omit the return type, e.g. `(Ljava/lang/String;)`
		const char *close_paren = strrchr (jniMethodSignature, ')');
		size_t prefix_len = close_paren == nullptr ? static_cast<size_t>(0) : static_cast<size_t>(close_paren - jniMethodSignature) + 1;
		if (prefix_len > 0 && prefix_len != signature_len) {
			for (const JniRemappingIndexMethodEntry *entry = first; entry != last; entry++) {
				if (entry->signature.length != 0 && equal (entry->signature, jniMethodSignature, prefix_len)) {
					return &entry->replacement;
				}
			}
		}
	}

	for (const JniRemappingIndexMethodEntry *entry = first; entry != last; entry++) {
		if (entry->signature.length == 0) {
			return &entry->replacement;
		}
	}

	return nullptr;
}

auto JniRemapping::lookup_replacement_field_info (const char *jniSourceType, const char *jniFieldName, const char *jniFieldSignature) noexcept -> const JniRemappingReplacementField*
{
	if (jni_remapping_data.field_replacement_index_count == 0 ||
	    jniSourceType == nullptr || *jniSourceType == '\0' ||
	    jniFieldName == nullptr || *jniFieldName == '\0') {
		return nullptr;
	}

	const JniRemappingIndexFieldTypeEntry *type = find_first (
		jni_remapping_data.field_replacement_index,
		jni_remapping_data.field_replacement_index_count,
		jniSourceType,
		strlen (jniSourceType)
	);
	if (type == nullptr || type->field_count == 0 || type->fields == nullptr) {
		return nullptr;
	}

	size_t field_name_len = strlen (jniFieldName);
	const JniRemappingIndexFieldEntry *first = find_first (type->fields, type->field_count, jniFieldName, field_name_len);
	if (first == nullptr) {
		return nullptr;
	}

	const JniRemappingIndexFieldEntry *end = type->fields + type->field_count;
	const JniRemappingIndexFieldEntry *last = first + 1;
	while (last != end && equal (last->name, jniFieldName, field_name_len)) {
		last++;
	}

	size_t signature_len = jniFieldSignature == nullptr ? static_cast<size_t>(0) : strlen (jniFieldSignature);
	if (signature_len > 0) {
		for (const JniRemappingIndexFieldEntry *entry = first; entry != last; entry++) {
			if (entry->signature.length != 0 && equal (entry->signature, jniFieldSignature, signature_len)) {
				return &entry->replacement;
			}
		}
	}

	for (const JniRemappingIndexFieldEntry *entry = first; entry != last; entry++) {
		if (entry->signature.length == 0) {
			return &entry->replacement;
		}
	}

	return nullptr;
}
