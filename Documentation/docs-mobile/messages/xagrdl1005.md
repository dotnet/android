---
title: .NET for Android error XAGRDL1005
description: Gradle dependency resolution is not supported in library projects.
ms.date: 12/17/2026
---
# .NET for Android error XAGRDL1005

## Example message

```text
Gradle dependency resolution is supported only when building Android applications. Disable '_AndroidGradleResolveDependencies' for this library project.
```

## Issue

Gradle dependency consumption adds Java archives to the current build, but it does
not yet emit transitive restore metadata for a NuGet package. A library project
could therefore build its managed bindings without passing the Java payloads to
applications that consume its package.

## Solution

Disable `_AndroidGradleResolveDependencies` when building a library project.
Gradle dependency resolution is supported only for Android applications.
