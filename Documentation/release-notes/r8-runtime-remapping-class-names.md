### Application publishing

- [GitHub Issue 13603](https://github.com/dotnet/android/issues/13603):
  `AndroidR8ObfuscationMode=runtime-remapping` now allows R8 to rename public
  and nested Java classes instead of keeping their names. Code that looks up
  classes by their original names with `Class.ForName` or
  `JNIEnv.FindClass(string)` needs appropriate R8 rules in
  `ProguardConfiguration`. Classes accessed only through these APIs may also
  need rules that prevent shrinking.
