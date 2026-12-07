---
title: .NET for Android error XAGRDL1001
description: XAGRDL1001 reports a failed Gradle command.
ms.date: 12/03/2026
---
# .NET for Android error XAGRDL1001

## Example message

```text
Gradle task 'module:assembleRelease' failed with exit code 1. See the Gradle output for details.
```

## Solution

Read the preceding Gradle output for the cause. Check the build script,
repository access, SDK/JDK paths, and compatibility of the Gradle and plugin
versions. Run the reported task with the selected wrapper to reproduce the
failure. Use detailed MSBuild output to include Gradle standard output.
