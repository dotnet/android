---
title: .NET for Android error XAGRDL1006
description: Could not read NuGet dependencies for Gradle.
---

# .NET for Android error XAGRDL1006

The NuGet assets file is missing, invalid, or does not contain the target
framework of the .NET for Android project. Gradle cannot use Maven
dependencies from NuGet until the project has been restored.

Restore the project for the target framework, then build again.
