#pragma once

#include <cstdlib>
#include <iterator>
#include <new>
#include <string_view>

#include <jni.h>

#include <shared/cpp-util.hh>

namespace xamarin::android
{
	class jstring_array_wrapper;

	// Owns each non-null JNI reference it receives until reassignment or destruction.
	class jstring_wrapper
	{
	public:
		explicit jstring_wrapper (JNIEnv *_env) noexcept
			: env (_env),
			  jstr (nullptr)
		{
			abort_if_invalid_pointer_argument (_env, "_env");
		}

		explicit jstring_wrapper (JNIEnv *_env, const jobject jo) noexcept
			: env (_env),
			  jstr (reinterpret_cast<jstring> (jo))
		{
			abort_if_invalid_pointer_argument (_env, "_env");
		}

		explicit jstring_wrapper (JNIEnv *_env, const jstring js) noexcept
			: env (_env),
			  jstr (js)
		{
			abort_if_invalid_pointer_argument (_env, "_env");
		}

		jstring_wrapper (const jstring_wrapper&) = delete;

		~jstring_wrapper () noexcept
		{
			release ();
		}

		jstring_wrapper& operator=(const jstring_wrapper&) = delete;

	private:
		[[gnu::always_inline]]
		void ensure_cstr () noexcept
		{
			if (cstr != nullptr || env == nullptr) {
				return;
			}

			cstr = env->GetStringUTFChars (jstr, nullptr);
		}

	public:
		const char* get_cstr () noexcept
		{
			if (jstr == nullptr) {
				return nullptr;
			}

			ensure_cstr ();
			return cstr;
		}

		// The view is valid until this wrapper is reassigned or destroyed.
		auto get_string_view () noexcept -> std::string_view
		{
			if (jstr == nullptr) {
				return {};
			}

			const char *characters = get_cstr ();
			abort_unless (characters != nullptr, "Failed to obtain JNI string characters");
			jsize length = env->GetStringUTFLength (jstr);
			abort_unless (length >= 0, "Failed to obtain JNI string length");
			return { characters, static_cast<size_t>(length) };
		}

		jstring_wrapper& operator= (const jobject new_jo) noexcept
		{
			assign (reinterpret_cast<jstring> (new_jo));
			return *this;
		}

		jstring_wrapper& operator= (const jstring new_js) noexcept
		{
			assign (new_js);
			return *this;
		}

	protected:
		void release () noexcept
		{
			if (jstr == nullptr) {
				return;
			}
			abort_unless (env != nullptr, "Cannot release a JNI string reference without a JNIEnv");

			// The UTF characters are fetched lazily, so there may be nothing to release here even
			// though we still own the reference itself.
			if (cstr != nullptr) {
				env->ReleaseStringUTFChars (jstr, cstr);
				cstr = nullptr;
			}

			jobjectRefType type = env->GetObjectRefType (jstr);
			switch (type) {
				case JNILocalRefType:
					env->DeleteLocalRef (jstr);
					break;

				case JNIGlobalRefType:
					env->DeleteGlobalRef (jstr);
					break;

				case JNIWeakGlobalRefType:
					env->DeleteWeakGlobalRef (jstr);
					break;

				case JNIInvalidRefType: // To hush compiler warning
					break;
			}

			jstr = nullptr;
		}

		void assign (const jstring new_js) noexcept
		{
			release ();
			if (new_js == nullptr) {
				return;
			}

			jstr = new_js;
		}

		friend class jstring_array_wrapper;

	private:
		jstring_wrapper ()
			: env (nullptr),
			  jstr (nullptr)
		{}

	private:
		JNIEnv *env;
		jstring jstr;
		const char *cstr = nullptr;
	};

	class jstring_array_wrapper
	{
	public:
		explicit jstring_array_wrapper (JNIEnv *_env) noexcept
			: jstring_array_wrapper(_env, nullptr)
		{}

		explicit jstring_array_wrapper (JNIEnv *_env, jobjectArray _arr)
			: env (_env),
			  arr (_arr)
		{
			abort_if_invalid_pointer_argument (_env, "_env");
			if (_arr == nullptr) {
				len = 0;
				wrappers = nullptr;
				return;
			}

			jsize array_length = _env->GetArrayLength (_arr);
			abort_unless (array_length >= 0, "Failed to obtain the JNI string array length");
			len = static_cast<size_t>(array_length);
			if (len <= std::size (static_wrappers)) {
				wrappers = static_wrappers;
				return;
			}

			size_t alloc_size = Helpers::multiply_with_overflow_check<size_t> (len, sizeof (jstring_wrapper));
			wrappers = static_cast<jstring_wrapper*> (std::malloc (alloc_size));
			abort_unless (wrappers != nullptr, "Failed to allocate the JNI string array wrapper");
			for (size_t i = 0; i < len; i++) {
				new (&wrappers [i]) jstring_wrapper ();
			}
		}

		~jstring_array_wrapper () noexcept
		{
			if (wrappers == nullptr || wrappers == static_wrappers) {
				return;
			}

			for (size_t i = 0; i < len; i++) {
				wrappers [i].~jstring_wrapper ();
			}
			std::free (wrappers);
		}

		size_t get_length () const noexcept
		{
			return len;
		}

		jstring_wrapper& operator[] (size_t index) noexcept
		{
			abort_unless (index < len, "JNI string array index out of range");

			if (wrappers [index].env == nullptr) {
				wrappers [index].env = env;
				wrappers [index].jstr = reinterpret_cast <jstring> (env->GetObjectArrayElement (arr, static_cast<jsize>(index)));
			}

			return wrappers [index];
		}

	private:
		JNIEnv *env;
		jobjectArray arr;
		size_t len;
		// Points to static_wrappers or storage allocated with malloc().
		jstring_wrapper *wrappers;
		jstring_wrapper  static_wrappers[5];
	};
}
