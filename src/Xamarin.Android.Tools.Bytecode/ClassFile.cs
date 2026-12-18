using System.Globalization;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;

namespace Xamarin.Android.Tools.Bytecode {

	// http://docs.oracle.com/javase/specs/jvms/se7/html/jvms-4.html#jvms-4.1
	public sealed class ClassFile {

		public ushort               MinorVersion;
		public ushort               MajorVersion;
		public ConstantPool         ConstantPool;
		public ClassAccessFlags     AccessFlags;

		ushort          thisClass;
		ushort          superClass;

		public Interfaces           Interfaces;
		public Fields               Fields;
		public Methods              Methods;
		public AttributeCollection  Attributes;

		// Set by KotlinFixups when this class is a Kotlin `@JvmInline value class`.
		// The value is the JNI type descriptor of the single backing field
		// (e.g. "J", "F", "I", "Ljava/lang/String;"). null otherwise.
		// See dotnet/java-interop#1431 (Phase 2).
		public string? KotlinInlineClassUnderlyingJniType { get; set; }

		// True when the value class has an `init` block, so construction must call `constructor-impl`.
		public bool KotlinInlineClassHasInit { get; set; }

		// True when this class is a Kotlin `companion object`.
		public bool IsKotlinCompanion { get; set; }

		public bool IsKotlinFunInterface { get; set; }

		// Set by KotlinFixups when this class is a Kotlin `data class`: the names of the
		// primary constructor parameters, which have the `componentN ()` functions.
		public string[]? KotlinDataClassComponents { get; set; }

		ClassSignature?             signature;


		public ClassFile (Stream stream)
		{
			ArgumentNullException.ThrowIfNull (stream);

			uint magic;
			if (!IsClassFile (stream, out magic))
				throw new BadImageFormatException ("Stream doesn't start with valid 0xCAFEBABE header! Found: 0x" + magic.ToString ("x", CultureInfo.InvariantCulture));

			MinorVersion    = stream.ReadNetworkUInt16 ();
			MajorVersion    = stream.ReadNetworkUInt16 ();
			ConstantPool    = new ConstantPool (stream);
			AccessFlags     = (ClassAccessFlags)stream.ReadNetworkUInt16 ();
			thisClass       = stream.ReadNetworkUInt16 ();
			superClass      = stream.ReadNetworkUInt16 ();
			Interfaces      = new Interfaces (ConstantPool, stream);
			Fields          = new Fields (ConstantPool, this, stream);
			Methods         = new Methods (ConstantPool, this, stream);
			Attributes      = new AttributeCollection (ConstantPool, stream);

			int e = stream.ReadByte ();
			if (e >= 0) {
				var trailing    = new System.Text.StringBuilder ();
				trailing.AppendFormat (CultureInfo.InvariantCulture, "{0:x2}", (byte) e);
				while ((e = stream.ReadByte ()) >= 0) {
					trailing.Append (" ");
					trailing.AppendFormat (CultureInfo.InvariantCulture, "{0:x2}", (byte) e);
				}
				throw new BadImageFormatException ($"Stream has trailing data?! {{{trailing}}}");
			}
		}

		public static bool IsClassFile (Stream stream)
		{
			ArgumentNullException.ThrowIfNull (stream);
			try {
				var magic = stream.ReadNetworkUInt32 ();
				if (magic != unchecked ((uint) 0xcafebabe))
					return false;
				return true;
			} catch  (BadImageFormatException) {
				return false;
			}
		}

		static bool IsClassFile (Stream stream, out uint magic)
		{
			ArgumentNullException.ThrowIfNull (stream);
			try {
				magic = stream.ReadNetworkUInt32 ();
				if (magic != unchecked ((uint) 0xcafebabe))
					return false;
				return true;
			} catch (BadImageFormatException) {
				magic = 0;
				return false;
			}
		}

		public ConstantPoolClassItem ThisClass {
			get {return (ConstantPoolClassItem) ConstantPool [thisClass];}
		}

		public ConstantPoolClassItem SuperClass {
			get {return (ConstantPoolClassItem) ConstantPool [superClass];}
		}

		public string PackageName {
			get {
				var name    = ThisClass.Name.Value;
				var slash   = name.LastIndexOf ('/');
				if (slash < 0)
					return "";
				return name.Substring (0, slash).Replace ('/', '.');
			}
		}

		public string FullJniName => "L" + ThisClass.Name.Value + ";";

		// `package-info.class` is a synthetic class that carries
		// package-level annotations (e.g. JSpecify's `@NullMarked`).
		// Its simple name is `package-info`.
		public bool IsPackageInfo {
			get {
				var name = ThisClass.Name.Value;
				var slash = name.LastIndexOf ('/');
				var simple = slash < 0 ? name : name.Substring (slash + 1);
				return simple == "package-info";
			}
		}

		public string? SourceFileName {
			get {
				var sourceFile  = Attributes.Get<SourceFileAttribute> ();
				return sourceFile == null ? null : sourceFile.FileName;
			}
		}

		public bool TryGetEnclosingMethodInfo (
				[NotNullWhen (true)] out string? declaringClass,
				out string? declaringMethod,
				out string? declaringDescriptor)
		{
			declaringClass = declaringMethod = declaringDescriptor = null;

			var enclosingMethod     = Attributes.Get<EnclosingMethodAttribute> ();
			if (enclosingMethod == null) {
				return false;
			}

			declaringClass          = enclosingMethod.Class.Name.Value;
			declaringMethod         = enclosingMethod.Method?.Name.Value;
			declaringDescriptor     = enclosingMethod.Method?.Descriptor.Value;
			return true;
		}

		public ClassSignature? GetSignature ()
		{
			if (this.signature != null)
				return this.signature;
			var sig = Attributes.Get<SignatureAttribute> ();
			return sig != null
				? (this.signature = new ClassSignature (sig.Value))
				: null;
		}

		public List<TypeInfo> GetInterfaces ()
		{
			var interfaces  = new List<TypeInfo> (Interfaces.Count);
			for (int i = 0; i < Interfaces.Count; ++i)
				interfaces.Add (new TypeInfo (Interfaces [i].Name.Value));

			var sig = GetSignature ();
			if (sig == null)
				return interfaces;

			if (interfaces.Count != sig.SuperinterfaceSignatures.Count)
				Console.Error.WriteLine ("class-parse: warning: Interfaces count ({0}) differs from Signature's Superinterfaces count ({1})!",
						Interfaces.Count, sig.SuperinterfaceSignatures.Count);
			int c = Math.Min (interfaces.Count, sig.SuperinterfaceSignatures.Count);
			for (int i = 0; i < c; ++i)
				interfaces [i].TypeSignature    = sig.SuperinterfaceSignatures [i];

			return interfaces;
		}

		public IList<InnerClassInfo> InnerClasses {
			get {
				var inner   = Attributes.Get<InnerClassesAttribute> ();
				if (inner == null)
					return new InnerClassInfo [0];
				return inner.Classes;
			}
		}

		public InnerClassInfo? InnerClass {
			get {
				return InnerClasses.SingleOrDefault (c => c.InnerClass == ThisClass);
			}
		}

		public ClassAccessFlags Visibility {
			get {
				var inner = InnerClass;
				if (inner == null)
					return AccessFlags;
				return inner.InnerClassAccessFlags;
			}
		}

		public bool IsStatic {
			get {
				var inner = InnerClass;
				if (inner == null)
					return false;
				return (inner.InnerClassAccessFlags & ClassAccessFlags.Static) != 0;
			}
		}

		public bool IsEnum {
			get {return (AccessFlags & ClassAccessFlags.Enum) != 0;}
		}

		public override string? ToString () => ThisClass?.Name.Value;
	}

	[Flags]
	public enum ClassAccessFlags {
		Public      = 0x0001,

		// Begin --only valid on inner types
		Private     = 0x0002,
		Protected   = 0x0004,
		Static      = 0x0008,
		// End   --only valid on inner types

		Final       = 0x0010,
		Super       = 0x0020,
		Interface   = 0x0200,
		Abstract    = 0x0400,
		Synthetic   = 0x1000,
		Annotation  = 0x2000,
		Enum        = 0x4000,
		Module      = 0x8000,

		// This is not a real Java ClassAccessFlags, it is used to denote non-exported public types
		Internal    = 0x10000000,
	}
}

