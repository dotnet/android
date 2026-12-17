---
title: .NET for Android error XAGRDL1006
description: A NuGet package contains a conflicting Gradle restore target.
ms.date: 12/17/2026
---

# .NET for Android error XAGRDL1006

## Example message

```text
Cannot pack Gradle dependencies for NuGet package 'My.Package' because an authored file at 'buildTransitive/My.Package.targets' conflicts with the generated Gradle restore files. Rename or remove the authored file.
```

## Issue

NuGet imports package MSBuild targets by package ID. The Gradle restore target
therefore needs the package-ID target path. An authored target at that path, or
at the corresponding `build/` path, conflicts with the generated target or is
not imported when NuGet selects `buildTransitive`. An authored Gradle script at
the generated package path also conflicts.

## Solution

Rename or remove the authored file at the path reported in the error, then pack
the binding library again.
