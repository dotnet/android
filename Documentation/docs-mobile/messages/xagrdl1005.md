---
title: .NET for Android warning XAGRDL1005
description: A NuGet package does not include the configured Gradle repository.
ms.date: 12/15/2026
---

# .NET for Android warning XAGRDL1005

## Example message

```text
The NuGet package does not include the repository configured by AndroidGradleRepositoryUrl. Consumers must configure a repository that can provide the Gradle dependencies.
```

## Issue

The project sets `AndroidGradleRepositoryUrl`. The package records the
resolved Maven artifacts, but does not include the repository URL or credentials.

## Solution

If the default repositories do not contain the artifacts, set
`AndroidGradleRepositoryUrl` in the consuming project to a repository that
provides them.
