using System.Diagnostics.CodeAnalysis;

// This file is used by Code Analysis to maintain SuppressMessage
// attributes that are applied to this project.
// Project-level suppressions either have no target or are given
// a specific target and scoped to a namespace, type, member, etc.
[assembly: SuppressMessage ("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "JniPeerMembers.Dispose(bool) calls this type's internal Dispose method, which disposes cached methods, subclass constructors, and the JNI peer type.", Scope = "type", Target = "~T:Java.Interop.JniPeerMembers.JniInstanceMethods")]

[assembly: SuppressMessage ("Design", "CA1008:Enums should have zero value", Justification = "Values match the JNI_VERSION constants; zero is not a supported JNI version.", Scope = "type", Target = "~T:Java.Interop.JniVersion")]

[assembly: SuppressMessage ("Design", "CA1012:Abstract types should not have constructors", Justification = "The public constructor is part of the released API; changing its accessibility would break compatibility.", Scope = "type", Target = "~T:Java.Interop.JniRuntime.JniObjectReferenceManager")]

[assembly: SuppressMessage ("Design", "CA1030:Use events where appropriate", Justification = "This isn't 'raising' an event; it's 'raising' a pending exception within the JVM.", Scope = "member", Target = "~M:Java.Interop.JniRuntime.RaisePendingException(System.Exception)")]

[assembly: SuppressMessage ("Design", "CA1024:Use properties where appropriate", Justification = "This is a released public method; replacing it with a property would break callers.", Scope = "member", Target = "~M:Java.Interop.JniRuntime.GetRegisteredRuntimes()")]

// See: 045b8af7, 6a42bb89, f60906cf, e10f7cb0, etc.
[assembly: SuppressMessage ("Design", "CA1034:Nested types should not be visible", Justification = "Deliberate choice to 'hide' these types from code completion for `Java.Interop.`.", Scope = "type", Target = "~T:Java.Interop.JniEnvironment.Exceptions")]
[assembly: SuppressMessage ("Design", "CA1034:Nested types should not be visible", Justification = "Deliberate choice to 'hide' these types from code completion for `Java.Interop.`.", Scope = "type", Target = "~T:Java.Interop.JniPeerMembers.JniStaticMethods")]
[assembly: SuppressMessage ("Design", "CA1034:Nested types should not be visible", Justification = "Deliberate choice to 'hide' these types from code completion for `Java.Interop.`.", Scope = "type", Target = "~T:Java.Interop.JniPeerMembers.JniStaticFields")]
[assembly: SuppressMessage ("Design", "CA1034:Nested types should not be visible", Justification = "Deliberate choice to 'hide' these types from code completion for `Java.Interop.`.", Scope = "type", Target = "~T:Java.Interop.JniRuntime.JniValueManager")]
[assembly: SuppressMessage ("Design", "CA1034:Nested types should not be visible", Justification = "Deliberate choice to 'hide' these types from code completion for `Java.Interop.`.", Scope = "type", Target = "~T:Java.Interop.JniEnvironment.References")]
[assembly: SuppressMessage ("Design", "CA1034:Nested types should not be visible", Justification = "Deliberate choice to 'hide' these types from code completion for `Java.Interop.`.", Scope = "type", Target = "~T:Java.Interop.JniRuntime.JniTypeManager")]
[assembly: SuppressMessage ("Design", "CA1034:Nested types should not be visible", Justification = "Deliberate choice to 'hide' these types from code completion for `Java.Interop.`.", Scope = "type", Target = "~T:Java.Interop.JniPeerMembers.JniInstanceMethods")]
[assembly: SuppressMessage ("Design", "CA1034:Nested types should not be visible", Justification = "Deliberate choice to 'hide' these types from code completion for `Java.Interop.`.", Scope = "type", Target = "~T:Java.Interop.JniPeerMembers.JniInstanceFields")]
[assembly: SuppressMessage ("Design", "CA1034:Nested types should not be visible", Justification = "Deliberate choice to 'hide' these types from code completion for `Java.Interop.`.", Scope = "type", Target = "~T:Java.Interop.JniRuntime.CreationOptions")]
[assembly: SuppressMessage ("Design", "CA1034:Nested types should not be visible", Justification = "Deliberate choice to 'hide' these types from code completion for `Java.Interop.`.", Scope = "type", Target = "~T:Java.Interop.JniRuntime.JniObjectReferenceManager")]
[assembly: SuppressMessage ("Design", "CA1034:Nested types should not be visible", Justification = "Deliberate choice to 'hide' these types from code completion for `Java.Interop.`.", Scope = "type", Target = "~T:Java.Interop.JniEnvironment.Monitors")]
[assembly: SuppressMessage ("Design", "CA1034:Nested types should not be visible", Justification = "Deliberate choice to 'hide' these types from code completion for `Java.Interop.`.", Scope = "type", Target = "~T:Java.Interop.JniEnvironment.Object")]
[assembly: SuppressMessage ("Design", "CA1034:Nested types should not be visible", Justification = "Deliberate choice to 'hide' these types from code completion for `Java.Interop.`.", Scope = "type", Target = "~T:Java.Interop.JniEnvironment.Strings")]
[assembly: SuppressMessage ("Design", "CA1034:Nested types should not be visible", Justification = "Deliberate choice to 'hide' these types from code completion for `Java.Interop.`.", Scope = "type", Target = "~T:Java.Interop.JniEnvironment.Types")]
[assembly: SuppressMessage ("Design", "CA1034:Nested types should not be visible", Justification = "Deliberate choice to 'hide' these types from code completion for `Java.Interop.`.", Scope = "type", Target = "~T:Java.Interop.JniEnvironment.InstanceFields")]
[assembly: SuppressMessage ("Design", "CA1034:Nested types should not be visible", Justification = "Deliberate choice to 'hide' these types from code completion for `Java.Interop.`.", Scope = "type", Target = "~T:Java.Interop.JniEnvironment.InstanceMethods")]
[assembly: SuppressMessage ("Design", "CA1034:Nested types should not be visible", Justification = "Deliberate choice to 'hide' these types from code completion for `Java.Interop.`.", Scope = "type", Target = "~T:Java.Interop.JniEnvironment.StaticFields")]
[assembly: SuppressMessage ("Design", "CA1034:Nested types should not be visible", Justification = "Deliberate choice to 'hide' these types from code completion for `Java.Interop.`.", Scope = "type", Target = "~T:Java.Interop.JniEnvironment.StaticMethods")]

[assembly: SuppressMessage ("Design", "CA1051:Do not declare visible instance fields", Justification = "Native registration consumes this released public field; replacing it with a property would break binary compatibility.", Scope = "member", Target = "~F:Java.Interop.JniNativeMethodRegistration.Name")]
[assembly: SuppressMessage ("Design", "CA1051:Do not declare visible instance fields", Justification = "Native registration consumes this released public field; replacing it with a property would break binary compatibility.", Scope = "member", Target = "~F:Java.Interop.JniNativeMethodRegistration.Signature")]
[assembly: SuppressMessage ("Design", "CA1051:Do not declare visible instance fields", Justification = "Native registration consumes this released public field; replacing it with a property would break binary compatibility.", Scope = "member", Target = "~F:Java.Interop.JniNativeMethodRegistration.Marshaler")]

[assembly: SuppressMessage ("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Released enum names mirror the JNI_VERSION naming convention; renaming them would break callers.", Scope = "type", Target = "~T:Java.Interop.JniVersion")]
[assembly: SuppressMessage ("Naming", "CA1707:Identifiers should not contain underscores", Justification = "The identifier is a released public property; renaming it would break callers.", Scope = "member", Target = "~P:Java.Interop.JniRuntime.CreationOptions.ClassLoader_LoadClass_id")]

[assembly: SuppressMessage ("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Can't break API", Scope = "member", Target = "~M:Java.Interop.JniEnvironment.Exceptions.ThrowNew(Java.Interop.JniObjectReference,System.String)")]

[assembly: SuppressMessage ("Performance", "CA1813:Avoid unsealed attributes", Justification = "Can't break public API", Scope = "type", Target = "~T:Java.Interop.JniValueMarshalerAttribute")]

[assembly: SuppressMessage ("Performance", "CA1815:Override equals and operator equals on value types", Justification = "A mutable native-registration descriptor has no supported value-equality contract.", Scope = "type", Target = "~T:Java.Interop.JniNativeMethodRegistration")]
[assembly: SuppressMessage ("Performance", "CA1815:Override equals and operator equals on value types", Justification = "This descriptor stores borrowed native addresses, not comparable managed values.", Scope = "type", Target = "~T:Java.Interop.JniNativeMethod")]
[assembly: SuppressMessage ("Performance", "CA1815:Override equals and operator equals on value types", Justification = "This descriptor contains a mutable registration collection, not a value-equality contract.", Scope = "type", Target = "~T:Java.Interop.JniNativeMethodRegistrationArguments")]
[assembly: SuppressMessage ("Performance", "CA1815:Override equals and operator equals on value types", Justification = "This mutable JNI transition owns pending-exception and disposal state, not a value-equality contract.", Scope = "type", Target = "~T:Java.Interop.JniTransition")]
