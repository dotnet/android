---
title: .NET for Android error XAGRDL1005
description: Gradle dependency resolution is not supported in Android library projects.
ms.date: 12/17/2026
---
# .NET for Android error XAGRDL1005

## Example message

```text
Gradle dependency resolution is supported only when building Android applications or binding projects. Disable '_AndroidGradleResolveDependencies' for this library project.
```

## Issue

Gradle dependency consumption adds Java archives to the current build. An Android
library project cannot pass those Java payloads to applications that consume its
package.

## Solution

Disable `_AndroidGradleResolveDependencies` when building an Android library
project. Gradle dependency resolution is supported for Android applications and
binding projects.
