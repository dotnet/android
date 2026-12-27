---
title: .NET for Android error XAGRDL1003
description: Gradle selected a Java version incompatible with an existing library or binding.
ms.date: 12/15/2026
---
# .NET for Android error XAGRDL1003

## Example message

```text
Gradle resolved Java dependency 'example:library' version '2.0', which is incompatible with version '1.0' provided by 'Example.Binding'. Align the Java payload and binding versions.
```

## Issue

Gradle resolved a newer Maven version than an existing Java library or binding
supplies, or the selected Java payload is older than its managed binding.
Including both versions would introduce duplicate Java classes, and using
only the older version might leave out classes or methods.

## Solution

Update the existing library or binding, or change the Gradle dependencies so
the Java payload is at least as new as its managed binding. The build compares
Maven artifact versions, not NuGet package versions.
