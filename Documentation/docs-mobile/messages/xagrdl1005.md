---
title: .NET for Android warning XAGRDL1005
description: A package restores Gradle dependencies without the project's custom repositories.
---

# .NET for Android warning XAGRDL1005

The project configures a custom Gradle dependency repository. `dotnet pack`
records the Maven coordinates to restore, but it doesn't include the repository
configuration or credentials in the NuGet package.

If the artifacts aren't available from the default repositories, tell consumers
to set `AndroidGradleRepositoryUrl` to a Maven repository that hosts them.
