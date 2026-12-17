---
title: .NET for Android error XAGRDL1003
description: XAGRDL1003 reports a Gradle dependency newer than an existing Java dependency.
ms.date: 12/03/2026
---
# .NET for Android error XAGRDL1003

## Example message

```text
Gradle resolved Java dependency 'com.example:library' version '2.0', but 'Example.Binding' already provides version '1.0'. Update the existing dependency to version '2.0' or later, or align the Gradle dependency versions.
```

## Issue

A Gradle project requires a newer Java library than an existing `AndroidLibrary`,
`AndroidMavenLibrary`, reference, or NuGet package supplies. Including both versions
would produce duplicate Java classes, while using the older version might cause
missing methods or classes at runtime.

## Solution

Update the existing library or binding package to supply the required version or
later. Alternatively, change the Gradle dependencies so that both dependency
graphs resolve compatible versions. Versions are compared using Maven version
ordering, not NuGet package version ordering.
