---
title: .NET for Android error XAGRDL1006
description: A Gradle payload has conflicting binding owners.
ms.date: 12/18/2026
---
# .NET for Android error XAGRDL1006

## Example message

```text
Gradle payload 'dependency.jar' requires conflicting binding ownership. Local binding is required for 'example:first', but 'Example.Binding' supplies an external binding for the same file.
```

## Issue

A JAR or AAR is processed as one file. If one Maven artifact in that file needs a
local binding while another is already bound by an external project or package,
the build cannot generate or suppress bindings for only part of the file.

## Solution

Use one binding owner for the file, or split the artifacts into separate files so
each binding owner can process its own payload.
