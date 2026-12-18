---
title: .NET for Android error XAGRDL1007
description: One Android library provides both bound and unbound Gradle API artifacts.
ms.date: 12/18/2026
---
# .NET for Android error XAGRDL1007

## Example message

```text
Android library 'libs/combined.jar' provides Java artifact 'example:bound:1.0', which 'Example.Binding' already binds, and Gradle API dependency 'example:api:1.0', which needs a binding. Use a separate AndroidLibrary item for each artifact.
```

## Issue

An `AndroidLibrary` item lists more than one Maven coordinate in its
`JavaArtifact` metadata. An existing binding already provides one of these
artifacts, and a direct Gradle `api` dependency needs a binding for another.
The build binds a library as a whole. Binding it would create a second binding
for the first artifact, and not binding it would omit the second artifact.

## Solution

Use a separate `AndroidLibrary` item for each Maven artifact, so that each item
can be bound or not bound on its own. If C# code does not use the Java types of
the second artifact, declare that dependency with `implementation` instead of
`api` in the Gradle build.
