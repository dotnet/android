#pragma once

namespace xamarin::android {
	class HostEnvironment
	{
	public:
		static void set_variable (const char*, const char*) noexcept {}
		static void set_system_property (const char*, const char*) noexcept {}
	};
}
