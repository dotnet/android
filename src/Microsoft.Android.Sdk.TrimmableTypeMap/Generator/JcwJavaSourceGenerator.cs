using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Microsoft.Android.Sdk.TrimmableTypeMap;

/// <summary>
/// Generates JCW (Java Callable Wrapper) .java source files from scanned <see cref="JavaPeerInfo"/> records.
/// Only processes ACW types (where <see cref="JavaPeerInfo.DoNotGenerateAcw"/> is false).
/// </summary>
/// <remarks>
/// <para>Each generated .java file looks like this (pseudo-Java):</para>
/// <code>
/// package com.example;
///
/// public class MainActivity
///     extends android.app.Activity
///     implements
///         mono.android.IGCUserPeer,
///         android.view.View.OnClickListener
/// {
///     static {
///         mono.android.Runtime.registerNatives (MainActivity.class);
///     }
///
///     public MainActivity (android.content.Context p0)
///     {
///         super (p0);
///         if (getClass () == MainActivity.class) nctor_0 (p0);
///     }
///     private native void nctor_0 (android.content.Context p0);
///
///     public void onCreate (android.os.Bundle p0)
///     {
///         n_onCreate (p0);
///     }
///     public native void n_onCreate (android.os.Bundle p0);
/// }
/// </code>
/// </remarks>
public sealed class JcwJavaSourceGenerator
{
	/// <summary>
	/// Generates .java source content for all ACW types and returns them as in-memory
	/// (relativePath, content) pairs. No filesystem IO is performed.
	/// </summary>
	public IReadOnlyList<GeneratedJavaSource> GenerateContent (IReadOnlyList<JavaPeerInfo> types, string? applicationJavaClass = null)
	{
		ArgumentNullException.ThrowIfNull (types);
		var results = new List<GeneratedJavaSource> ();
		var generatedPeerNames = types.Where (type => !type.DoNotGenerateAcw && !type.IsInterface)
			.Select (type => type.JavaName).ToHashSet (StringComparer.Ordinal);
		foreach (var type in types) {
			if (type.DoNotGenerateAcw || type.IsInterface) continue;
			using var writer = new StringWriter ();
			Generate (type, writer, applicationJavaClass, generatedPeerNames);
			results.Add (new GeneratedJavaSource (GetRelativePath (type), writer.ToString ()));
		}
		return results;
	}

	/// <summary>
	/// Generates a single .java source file for the given type.
	/// </summary>
	public void Generate (JavaPeerInfo type, TextWriter writer, string? applicationJavaClass = null)
	{
		Generate (type, writer, applicationJavaClass, new HashSet<string> (StringComparer.Ordinal) { type.JavaName });
	}

	static void Generate (JavaPeerInfo type, TextWriter writer, string? applicationJavaClass, IReadOnlySet<string> generatedPeerNames)
	{
		writer.NewLine = "\n";
		WritePackageDeclaration (type, writer);
		WriteAnnotations (type.Annotations, writer);
		WriteClassDeclaration (type, writer, applicationJavaClass, generatedPeerNames);
		WriteStaticInitializer (type, writer);
		WriteConstructors (type, writer, generatedPeerNames);
		WriteFields (type, writer, generatedPeerNames);
		WriteMethods (type, writer, generatedPeerNames);
		WriteGCUserPeerMethods (writer);
		WriteClassClose (writer);
	}

	static string GetRelativePath (JavaPeerInfo type)
	{
		JniSignatureHelper.ValidateJniName (type.JavaName);
		return type.JavaName + ".java";
	}


	/// <summary>
	/// Validates that the JNI name is well-formed: non-empty, each segment separated by '/'
	/// is a supported NFC Java 21 identifier, and no segment is reserved.
	/// This also prevents path traversal (e.g., ".." segments, rooted paths, backslashes).
	/// </summary>
	static void WritePackageDeclaration (JavaPeerInfo type, TextWriter writer)
	{
		string? package = JniSignatureHelper.GetJavaPackageName (type.JavaName);
		if (package != null) {
			writer.Write ("package ");
			writer.Write (package);
			writer.WriteLine (';');
			writer.WriteLine ();
		}
	}

	static void WriteClassDeclaration (JavaPeerInfo type, TextWriter writer, string? applicationJavaClass, IReadOnlySet<string> generatedPeerNames)
	{
		string abstractModifier = type.IsAbstract && !type.IsInterface ? "abstract " : "";
		string className = JniSignatureHelper.GetJavaSimpleName (type.JavaName);

		writer.Write ($"public {abstractModifier}class {className}\n");

		// extends clause
		if (type.BaseJavaName != null) {
			string baseName = JniSignatureHelper.JniNameToJavaName (type.BaseJavaName, generatedPeerNames);
			// A user Application subclass normally extends android.app.Application, but when
			// $(AndroidApplicationJavaClass) is set (e.g. android.support.multidex.MultiDexApplication
			// when $(AndroidEnableMultiDex) is true) it must extend that class instead.
			if (!applicationJavaClass.IsNullOrEmpty () && baseName == "android.app.Application") {
				baseName = applicationJavaClass;
			}
			writer.WriteLine ($"\textends {baseName}");
		}

		// implements clause — always includes IGCUserPeer, plus any implemented interfaces
		writer.Write ("\timplements\n\t\tmono.android.IGCUserPeer");

		foreach (var iface in type.JavaCallableWrapperInterfaceJavaNames ?? type.ImplementedInterfaceJavaNames) {
			writer.Write ($",\n\t\t{JniSignatureHelper.JniNameToJavaName (iface, generatedPeerNames)}");
		}

		writer.WriteLine ();
		writer.WriteLine ('{');
	}

	static void WriteStaticInitializer (JavaPeerInfo type, TextWriter writer)
	{
		string className = JniSignatureHelper.GetJavaSimpleName (type.JavaName);

		// Application and Instrumentation types cannot call registerNatives in their
		// static initializer — the runtime isn't ready yet at that point. Instead we
		// rely on ApplicationRegistration.registerApplications() (invoked from
		// MonoPackageManager.LoadApplication, which runs from MonoRuntimeProvider.attachInfo)
		// to register natives for these classes. However, Application.attachBaseContext
		// fires *before* ContentProvider.attachInfo, so an override of attachBaseContext
		// on a user Application subclass can invoke a native callback before
		// registerApplications() has run. To cover that early-callback window we also
		// emit a lazy one-time __md_registerNatives() helper and call it at the top of
		// each generated native-method wrapper.
		if (type.CannotRegisterInStaticConstructor) {
			if (!type.MarshalMethods.Any (method => !method.IsConstructor)) {
				return;
			}
			writer.Write ($$"""
	private static boolean __md_natives_registered;
	private static synchronized void __md_registerNatives ()
	{
		if (!__md_natives_registered) {
			mono.android.Runtime.registerNatives ({{className}}.class);
			__md_natives_registered = true;
		}
	}


""");
			return;
		}

		writer.Write ($$"""
	static {
		mono.android.Runtime.registerNatives ({{className}}.class);
	}


""");
	}

	static void WriteConstructors (JavaPeerInfo type, TextWriter writer, IReadOnlySet<string> generatedPeerNames)
	{
		string simpleClassName = JniSignatureHelper.GetJavaSimpleName (type.JavaName);

		foreach (var ctor in type.JavaConstructors) {
			var ctorParams = JniSignatureHelper.ParseParameters (ctor.JniSignature);
			string parameters = FormatParameterList (ctorParams, generatedPeerNames);
			string superArgs = ctor.SuperArgumentsString ?? FormatArgumentList (ctorParams);
			string args = FormatArgumentList (ctorParams);
			string throwsClause = FormatThrowsClause (ctor.ThrownNames, generatedPeerNames);

			WriteAnnotations (ctor.Annotations, writer);
			writer.Write ($$"""
	public {{simpleClassName}} ({{parameters}}){{throwsClause}}
	{
		super ({{superArgs}});

""");

			if (!type.IsAbstract && !type.CannotRegisterInStaticConstructor) {
				writer.Write ($$"""
		if (getClass () == {{simpleClassName}}.class) nctor_{{ctor.ConstructorIndex}} ({{args}});

""");
			}

			writer.Write ($$"""
	}


""");
		}

		// Write native constructor declarations
		if (!type.IsAbstract && !type.CannotRegisterInStaticConstructor) {
			foreach (var ctor in type.JavaConstructors) {
				var nativeCtorParams = JniSignatureHelper.ParseParameters (ctor.JniSignature);
				string parameters = FormatParameterList (nativeCtorParams, generatedPeerNames);
				writer.WriteLine ($"\tprivate native void nctor_{ctor.ConstructorIndex} ({parameters});");
			}

			if (type.JavaConstructors.Count > 0) {
				writer.WriteLine ();
			}
		}
	}

	static void WriteFields (JavaPeerInfo type, TextWriter writer, IReadOnlySet<string> generatedPeerNames)
	{
		foreach (var field in type.JavaFields) {
			WriteAnnotations (field.Annotations, writer);
			writer.Write ('\t');
			writer.Write (field.Visibility);
			writer.Write (' ');
			if (field.IsStatic) {
				writer.Write ("static ");
			}
			writer.Write (field.JniTypeName is not null
				? JniSignatureHelper.JniTypeToJava (field.JniTypeName, generatedPeerNames)
				: field.JavaTypeName);
			writer.Write (' ');
			writer.Write (field.FieldName);
			writer.Write (" = ");
			writer.Write (field.InitializerMethodName);
			writer.WriteLine (" ();");
		}

		if (type.JavaFields.Count > 0) {
			writer.WriteLine ();
		}
	}

	const string AttachBaseContextSignature = "(Landroid/content/Context;)V";
	const string IsolatedProcessInitLine = "\t\tnet.dot.android.ApplicationRegistration.initializeIsolatedProcess (this, p0);\n";

	static bool IsAttachBaseContext (MarshalMethodInfo method) =>
		!method.IsConstructor && !method.IsStatic &&
		method.JniName == "attachBaseContext" && method.JniSignature == AttachBaseContextSignature;

	static void WriteMethods (JavaPeerInfo type, TextWriter writer, IReadOnlySet<string> generatedPeerNames)
	{
		string registerNativesLine = type.CannotRegisterInStaticConstructor
			? "\t\t__md_registerNatives ();\n"
			: "";

		// Android does not start content providers in isolated processes, so an
		// Application must start the runtime before any native method is called.
		if (type.IsApplicationSubclass && !type.MarshalMethods.Any (IsAttachBaseContext)) {
			writer.Write ($$"""

	@Override
	protected void attachBaseContext (android.content.Context p0)
	{
{{IsolatedProcessInitLine}}		super.attachBaseContext (p0);
	}

""");
		}

		foreach (var method in type.MarshalMethods) {
			if (method.IsConstructor) {
				continue;
			}

			string methodPrefix = type.IsApplicationSubclass && IsAttachBaseContext (method)
				? IsolatedProcessInitLine + registerNativesLine
				: registerNativesLine;
			string jniReturnType = JniSignatureHelper.ParseReturnTypeString (method.JniSignature);
			string javaReturnType = JniSignatureHelper.JniTypeToJava (jniReturnType, generatedPeerNames);
			bool isVoid = jniReturnType == "V";
			var methodParams = JniSignatureHelper.ParseParameters (method.JniSignature);
			string parameters = FormatParameterList (methodParams, generatedPeerNames);
			string args = FormatArgumentList (methodParams);
			string returnPrefix = isVoid ? "" : "return ";

			// throws clause for [Export] methods
			string throwsClause = FormatThrowsClause (method.ThrownNames, generatedPeerNames);

			if (method.Connector != null && !method.IsExport) {
				writer.WriteLine ();
				WriteAnnotations (method.Annotations, writer);
				// [Register] can describe managed compatibility methods absent from the Java
				// supertype, so it does not imply that @Override is valid.
				writer.Write ($$"""
	public {{javaReturnType}} {{method.JniName}} ({{parameters}}){{throwsClause}}
	{
{{methodPrefix}}		{{returnPrefix}}{{method.NativeCallbackName}} ({{args}});
	}
	public native {{javaReturnType}} {{method.NativeCallbackName}} ({{parameters}});

""");
			} else {
				string access = method.IsExport && method.JavaAccess != null ? method.JavaAccess : "public";
				string staticKeyword = method.IsStatic ? "static " : "";
				writer.WriteLine ();
				WriteAnnotations (method.Annotations, writer);
				writer.Write ($$"""
	{{access}} {{staticKeyword}}{{javaReturnType}} {{method.JniName}} ({{parameters}}){{throwsClause}}
	{
{{methodPrefix}}		{{returnPrefix}}{{method.NativeCallbackName}} ({{args}});
	}
	{{access}} {{staticKeyword}}native {{javaReturnType}} {{method.NativeCallbackName}} ({{parameters}});

""");
			}
		}
	}

	static void WriteAnnotations (IReadOnlyList<JavaAnnotationInfo> annotations, TextWriter writer)
	{
		foreach (var annotation in annotations) {
			writer.Write ('@');
			writer.Write (annotation.Name);
			if (annotation.Properties.Count > 0) {
				writer.Write (" (");
				bool first = true;
				foreach (var property in annotation.Properties) {
					if (!first) {
						writer.Write (", ");
					}
					writer.Write (property.Key);
					writer.Write (" = ");
					writer.Write (property.Value);
					first = false;
				}
				writer.Write (')');
			}
			writer.WriteLine ();
		}
	}

	static void WriteGCUserPeerMethods (TextWriter writer)
	{
		writer.Write ("""

	private java.util.ArrayList refList;
	public void monodroidAddReference (java.lang.Object obj)
	{
		if (refList == null)
			refList = new java.util.ArrayList ();
		refList.add (obj);
	}

	public void monodroidClearReferences ()
	{
		if (refList != null)
			refList.clear ();
	}

""");
	}

	static void WriteClassClose (TextWriter writer)
	{
		writer.WriteLine ('}');
	}

	static string FormatThrowsClause (IReadOnlyList<string>? thrownNames, IReadOnlySet<string> generatedPeerNames)
	{
		if (thrownNames == null || thrownNames.Count == 0) {
			return "";
		}

		var javaNames = new string [thrownNames.Count];
		for (int i = 0; i < thrownNames.Count; i++) {
			javaNames [i] = JniSignatureHelper.JniNameToJavaName (thrownNames [i], generatedPeerNames);
		}
		return $"\n\t\tthrows {string.Join (", ", javaNames)}";
	}

	static string FormatParameterList (IReadOnlyList<JniParameterInfo> parameters, IReadOnlySet<string> generatedPeerNames)
	{
		if (parameters.Count == 0) {
			return "";
		}

		var sb = new System.Text.StringBuilder ();
		for (int i = 0; i < parameters.Count; i++) {
			if (i > 0) {
				sb.Append (", ");
			}
			sb.Append (JniSignatureHelper.JniTypeToJava (parameters [i].JniType, generatedPeerNames));
			sb.Append (" p");
			sb.Append (i);
		}
		return sb.ToString ();
	}

	static string FormatArgumentList (IReadOnlyList<JniParameterInfo> parameters)
	{
		if (parameters.Count == 0) {
			return "";
		}

		var sb = new System.Text.StringBuilder ();
		for (int i = 0; i < parameters.Count; i++) {
			if (i > 0) {
				sb.Append (", ");
			}
			sb.Append ('p');
			sb.Append (i);
		}
		return sb.ToString ();
	}

}
