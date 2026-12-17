---
title: .NET for Android warning XAGRDL1004
description: XAGRDL1004 reports a Gradle API dependency that already has a managed binding.
ms.date: 12/03/2026
---
# .NET for Android warning XAGRDL1004

## Example message

```text
Gradle API dependency 'com.example:library:1.0' is already bound by 'Example.Binding' (version '1.0'). Duplicate Gradle binding generation will be skipped. Use the existing managed binding instead.
```

## Issue

A direct Gradle `api` dependency would create bindings for Java types that an
existing library, reference, or NuGet package already binds. The existing version
is equal to or newer than the Gradle version, so duplicate binding generation is
skipped. A duplicate Java payload is also skipped when the existing dependency
already supplies it. Packages that use Gradle to restore their Java payload
instead retain one unbound Gradle artifact.

## Solution

Use the managed types provided by the existing binding. If the dependency is only
needed from Java or Kotlin, declare it with `implementation` rather than `api`.
An existing unbound `AndroidLibrary` is instead reused with binding enabled;
unbound duplicates are skipped without this warning.
