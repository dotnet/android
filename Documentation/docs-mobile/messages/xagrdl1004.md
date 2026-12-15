---
title: .NET for Android warning XAGRDL1004
description: An existing binding already provides a Gradle API dependency.
ms.date: 12/15/2026
---
# .NET for Android warning XAGRDL1004

## Example message

```text
Gradle API dependency 'example:library:1.0' is already bound by 'Example.Binding' (version '1.0').
```

## Issue

A direct Gradle `api` dependency would create bindings for Java types that an
existing binding already provides. The build keeps the existing binding and
doesn't generate a second one.

## Solution

Use the existing managed types. If the dependency is only needed from Java or
Kotlin, declare it with `implementation` instead of `api`.
