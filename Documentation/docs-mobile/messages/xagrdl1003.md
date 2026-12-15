---
title: .NET for Android error XAGRDL1003
description: Gradle selected a newer version than an existing Java library.
ms.date: 12/15/2026
---
# .NET for Android error XAGRDL1003

## Example message

```text
Gradle resolved Java dependency 'example:library' version '2.0', but 'Example.Binding' already provides version '1.0'.
```

## Issue

Gradle resolved a newer Maven version than an existing Java library or binding
supplies. Including both versions would introduce duplicate Java classes, and
using only the older version might leave out classes or methods.

## Solution

Update the existing library or binding, or change the Gradle dependencies so
both builds use compatible versions. The build compares Maven artifact versions,
not NuGet package versions.
