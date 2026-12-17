---
title: .NET for Android error XAGRDL1003
description: Gradle and an existing Java library provide incompatible versions.
ms.date: 12/15/2026
---
# .NET for Android error XAGRDL1003

## Example message

```text
Gradle resolved Java dependency 'example:library' version '2.0', but 'Example.Binding' already provides version '1.0'.
```

## Issue

Gradle resolved a Maven version that differs from the version supplied by an
existing Java library or binding. Binding a different binary than the one the
app packages can leave classes or methods unresolved at compile time or runtime.

## Solution

Update the existing library or binding, or change the Gradle dependencies so
the binding and packaged Java payload use compatible versions. The build
compares Maven artifact versions, not NuGet package versions.
