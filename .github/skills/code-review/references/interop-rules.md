# Managed ↔ Native Interop Review Rules

Rules for managed/native boundaries and Java/JNI name handling. Load for interop
markers, Java/JNI name conversions, or changes under Java.Interop, Mono.Android,
native runtime, or TrimmableTypeMap paths.

---

## JNI Interop Checks (`src/Java.Interop/`, `src/Mono.Android/`)

| Check | What to look for |
|-------|-----------------|
| **`JniObjectReference` lifecycle** | Track local/global ownership and transfer semantics. Release owned references at the correct boundary; don't dispose borrowed references or release transferred ownership twice. |
| **`JniPeerMembers` for method/field IDs** | Method and field IDs should be cached via `JniPeerMembers.InstanceMethods`, `JniPeerMembers.StaticMethods`, or `JniPeerMembers.InstanceFields`. Looking up IDs on every call is expensive. |
| **Virtual vs non-virtual dispatch** | Overridable class methods use `InvokeVirtual*Method (..., this, ...)`, which dispatches to Java overrides and calls the Java base for managed `base` calls. Unconditional `JNIEnv.CallNonvirtual*` bypasses Java subclass overrides. Use `InvokeNonvirtual*` only when the call must target a specific implementation, such as a default interface method. |
| **`[Register]` attribute accuracy** | `[Register]` attributes must exactly match the Java method name and JNI signature. Mismatches cause `NoSuchMethodError` at runtime. Verify against the Java API description. |
| **JNI transitions for native callbacks** | Generated callbacks use `JniMarshal.SafeInvokeAction`/`SafeInvokeFunc` or typed helpers to handle transitions and exceptions. |
| **Exception checking after JNI calls** | Handle pending Java exceptions according to the wrapper contract. `JniEnvironment.Exceptions.ExceptionOccurred()` returns an owned local reference when valid. |
| **Thread-local JNI environments** | Use `JniEnvironment.EnvironmentPointer` for the current thread; never cache a `JNIEnv*` across threads. |
| **Retaining JNI handle owners (`GC.KeepAlive`)** | `.Handle`, `.PeerReference`, `new JValue (peer)`, and `new JniArgumentValue (peer)` copy raw handles without rooting peers. On CoreCLR/NativeAOT, Java reachability doesn't protect copied handles: `JavaMarshalGCBridge` deletes and replaces grefs of unreachable peers (even `java.lang.Class`), causing CheckJNI `use of deleted global reference` aborts. See checklist below. |

---

## JNI Peer Lifetimes (`GC.KeepAlive`) Review Checklist

Applies to `src/Java.Interop/`, `src/Mono.Android/`, `src/generator/`, and handwritten JNI:

| Pattern | Severity | What to verify |
|---------|----------|----------------|
| **Borrowed handles (`Handle`, `PeerReference`, `JValue`, `JniArgumentValue`)** | ❌ error | Prefer `JniPeerMembers.InstanceMethods.Invoke*`/`JniInstanceFields.*` and `ToLocalJniHandle` over raw `JNIEnv.Call*Method (Handle, ...)`; when touching raw calls, migrate where applicable and check dispatch semantics. If raw calls remain, keep every owner (`this` and peer args) alive via straight-line `GC.KeepAlive` right after JNI/P/Invoke (before error checks/conversions), or in an existing `finally` block that already performs real cleanup (`DeleteLocalRef`, `Dispose`, etc.). |
| **Keepalive-only `try`/`finally`** | ⚠️ warning | Do not wrap a call in `try { ... } finally { GC.KeepAlive (...); }` when no other exception-path cleanup exists. Straight-line `GC.KeepAlive` after the call already keeps the object live across the call (including if it throws), whereas `try`/`finally` adds EH metadata and blocks JIT inlining. Put `GC.KeepAlive` in `finally` only when a `finally` block is already needed for real cleanup, or when the JIT could prove the preceding call always throws after using the borrowed handle. |
| **`WithLocalJniHandle` / `fixed`** | ❌ error | `WithLocalJniHandle (arg, ...)` retains `arg`, **not** `this`; `fixed` pins the array, **not** `this`. Require `GC.KeepAlive (this)`. |
| **`NewLocalRef ()` on `PeerReference`** | ❌ error | Require `GC.KeepAlive (peer)` afterward (including `ConditionalWeakTable` proxies); read `PeerReference` once into a local before `.IsValid`/`.NewLocalRef ()`. Note: this prevents early GC, not concurrent `Dispose ()`, which still requires synchronization or a caller contract. |
| **Handwritten `JNIEnv.FinishCreateInstance (Handle, ...)`** | ❌ error | Passes a raw `Handle` without retaining `this`; require `GC.KeepAlive (this)` afterward (or use `JniPeerMembers.InstanceMethods.FinishCreateInstance`, which retains `self`). |
| **Multi-call native wrappers** | ❌ error | Types retaining a native buffer or borrowed `JniObjectReference` across calls must hold a strong peer reference until final release, keep it alive across release calls, and clear it once disposed. |
| **Unrooted peer / `WeakReference` race** | ❌ error | Don't store a new peer only in a `WeakReference` before Java holds it, or split `IsAlive` and `.Target` reads; bind a strong local (`if (wref?.Target is T x)`) across registration and return. |
| **Inaccurate `// SAFETY:` lifetime claims** | ⚠️ warning | Flag comments claiming a peer is retained without `GC.KeepAlive` or a later use, or edits that drop existing ABI/type contracts. |

**Do NOT flag:** locally owned refs deleted in `finally` (`NewString`, `NewArray`, `ToLocalJniHandle`, `GetObjectClass`); `this` in `JniPeerMembers.InstanceMethods.Invoke*`/`FinishCreateInstance`/`JniInstanceFields.*`; non-finalizable `JniType`/static `class_ref`; enclosing `using`/`lock`; low-level raw-`IntPtr` APIs (`JNIEnv.Call*Method (IntPtr, ...)`) with `/// <safety>`.

---

## Java Type Names

Determine the required representation at each changed call site:

| Representation | Nested-class example | Typical consumers |
|----------------|----------------------|-------------------|
| **JNI internal name** | `android/view/View$OnClickListener` | JNI registration, descriptors after removing `L`/`;`, runtime JNI lookup |
| **Java binary name** | `android.view.View$OnClickListener` | `Class.forName`, Android manifests, ACW maps, ProGuard/R8 class rules |
| **Java source name** | `android.view.View.OnClickListener` | Generated `.java` type references such as `extends`, `implements`, parameters, and return types |
| **Managed nested type name** | `Android.Views.View+IOnClickListener` | Managed metadata and assembly-qualified names |

- Read conversion helpers instead of trusting their names, and compare their full behavior with any inline logic they replace.
- Trace serialized names to the final consumer; correctness is per call site.
- Preserve `$` for binary-name consumers. Replace it with `.` only for Java source names.

---

## P/Invoke & Marshaling Checks

| Check | What to look for |
|-------|-----------------|
| **`static_cast` over C-style casts** | `static_cast<int>(val)` is checked at compile time. `(int)val` can silently reinterpret bits. Always use C++ casts in interop boundaries. |
| **`nullptr` over `NULL`** | `NULL` is `0` in C++, which can silently convert to integral types. `nullptr` has proper pointer semantics. |
| **Struct field ordering for padding** | When defining structs shared between managed and native code, order fields largest-to-smallest to minimize padding. Explicit `[StructLayout(LayoutKind.Sequential)]` and matching C struct must be kept in sync. |
| **Bool marshalling** | Boolean marshalling is a common source of bugs. C++ `bool` is 1 byte, Windows `BOOL` is 4 bytes. When P/Invoking, explicitly specify `[MarshalAs(UnmanagedType.U1)]` or `[MarshalAs(UnmanagedType.Bool)]` (4-byte). |
| **String marshalling charset** | P/Invoke string parameters should specify `CharSet.Unicode` (UTF-16) or use `[MarshalAs(UnmanagedType.LPUTF8Str)]` for UTF-8. Don't rely on the default (ANSI on Windows). |
