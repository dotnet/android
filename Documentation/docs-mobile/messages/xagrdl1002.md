---
title: .NET for Android error XAGRDL1002
description: Gradle didn't produce valid dependency results.
ms.date: 12/15/2026
---
# .NET for Android error XAGRDL1002

## Example message

```text
Gradle did not produce valid dependency results in 'obj/Debug/gradle/Release/net-android-gradle.dependencies.json'.
```

## Solution

The Gradle dependency results file is missing, invalid, or refers to a file
that isn't available. Check the Gradle output for details. Keep Gradle's cache
available until the .NET build finishes.

If the message names `gradle.references.json`, rebuild the referenced project
without `--no-dependencies` or `NoBuild=true` to refresh its saved outputs.
