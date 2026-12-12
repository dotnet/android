# Kotlin metadata extractor

This experimental SDK build tool reads Kotlin metadata without loading any
classes from the input JARs. It does not run during binding builds and does
not change `api.xml` or generated bindings.

Run from the repository root with the repository JDK:

```powershell
& build-tools\gradle\gradlew.bat -p src\kotlin-metadata-extractor test jar
java -jar src\kotlin-metadata-extractor\build\libs\kotlin-metadata-extractor.jar --archive input.jar --output metadata.json
```

Repeat `--archive` for additional JARs. The test compiles the existing Kotlin
fixtures and checks `AmbiguousOverloads`, `UByteArray`, `MemberLength`, and
`ReferenceValues` against the executable JAR. Use `--offline` after Gradle
has cached the dependencies.

## Descriptor version 1

The JSON format is internal and can change. `schemaVersion` identifies the
format. `toolVersion`, `kotlinMetadataReader`, and `asm` identify the writer
and readers. `inputs` lists archives by file name and SHA-256, sorted by name
then hash. Repeated paths to the same resolved file are ignored. `classes`
is sorted by JVM internal name (`binaryName`, with `/` between packages and
`$` for nested classes). An `origin` identifies the zero-based archive
index, ZIP entry, and SHA-256 of the class bytes. There are no absolute paths.
Class entries are parsed concurrently; final sorting keeps output independent
of archive entry order. Java-only classes use a constant-pool check and skip
Kotlin member indexing.

`kotlin` is null for Java-only classes. For Kotlin classes it records the
annotation kind, metadata version, extra flags, and package name override.
Class, file facade, multifile facade, multifile part, and synthetic class
metadata stay separate. Facades list their parts; parts name their facade.
Synthetic lambda declarations are retained when present.

Declarations contain source names, visibility, Kotlin types, and the
relevant class, property, function, constructor, and parameter flags.
Class declarations record companion, data, fun-interface, and value-class
facts. Types identify their classifier or scoped type parameter and retain
projections, nullability, and outer and flexible types where present.

A JVM signature is null if the official reader has no signature.
Otherwise its `name` and full `descriptor` identify a slot on the class.
`present` says that a method or field with that exact signature exists on
this owner. It does not mean the slot is public or callable through a
binding. For example, the descriptor associates `UByteArray.contains`
with its static implementation, not with the extra instance method.
The tool does not infer bridges, overloads, or helper relationships.

## Errors and limits

Only base JAR class entries are read. Non-class entries, `module-info.class`,
and `META-INF` entries (including all multi-release variants) are skipped.
Raw AARs are not supported. Duplicate class owners, invalid input,
unsupported or corrupt Kotlin metadata, and output errors fail with a
nonzero exit code. The reader runs in strict mode with no fallback.

Invalid arguments or an output path that aliases an input are rejected
before changing the output. Once extraction starts, an old output is
removed. A new descriptor appears only after every input succeeds and the
temporary sibling file is atomically renamed.
