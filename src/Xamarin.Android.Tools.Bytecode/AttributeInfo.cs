using System.Globalization;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace Xamarin.Android.Tools.Bytecode {

	public sealed class AttributeCollection : Collection<AttributeInfo> {

		public  ConstantPool    ConstantPool        {get; private set;}

		public AttributeCollection (ConstantPool constantPool, Stream stream)
		{
			ConstantPool    = constantPool;
			var count       = stream.ReadNetworkUInt16 ();
			for (int i = 0; i < count; ++i) {
				Add (AttributeInfo.CreateFromStream (constantPool, stream));
			}
		}

		public IEnumerable<AttributeInfo> GetInfos (string name)
		{
			return this.Where (a => a.Name == name);
		}

		public T? Get<T> ()
			where T : AttributeInfo
		{
			return (T?) GetInfos (AttributeInfo.GetAttributeName<T>()).SingleOrDefault ();
		}
	}

	// http://docs.oracle.com/javase/specs/jvms/se7/html/jvms-4.html#jvms-4.7
	public class AttributeInfo {

		public  const   string  Code                    = "Code";
		public  const   string  ConstantValue           = "ConstantValue";
		public  const   string  Deprecated              = "Deprecated";
		public  const   string  Exceptions              = "Exceptions";
		public  const   string  EnclosingMethod         = "EnclosingMethod";
		public  const   string  InnerClasses            = "InnerClasses";
		public  const   string  LocalVariableTable      = "LocalVariableTable";
		public  const   string  MethodParameters        = "MethodParameters";
		public  const   string  Module                  = "Module";
		public  const   string  ModulePackages          = "ModulePackages";
		public  const   string  Record                  = "Record";
		public  const   string  Signature               = "Signature";
		public  const   string  SourceFile              = "SourceFile";
		public  const   string  StackMapTable           = "StackMapTable";
		public	const	string	RuntimeVisibleAnnotations	= "RuntimeVisibleAnnotations";
		public	const	string	RuntimeInvisibleAnnotations	= "RuntimeInvisibleAnnotations";
		public	const	string	RuntimeVisibleParameterAnnotations   = "RuntimeVisibleParameterAnnotations";
		public	const	string	RuntimeInvisibleParameterAnnotations = "RuntimeInvisibleParameterAnnotations";
		public	const	string	RuntimeVisibleTypeAnnotations	= "RuntimeVisibleTypeAnnotations";
		public	const	string	RuntimeInvisibleTypeAnnotations	= "RuntimeInvisibleTypeAnnotations";

		ushort          nameIndex;

		public  ConstantPool    ConstantPool        {get; private set;}

		protected AttributeInfo (ConstantPool constantPool, ushort nameIndex, Stream stream)
		{
			ArgumentNullException.ThrowIfNull (constantPool);
			ArgumentNullException.ThrowIfNull (stream);

			ConstantPool    = constantPool;
			this.nameIndex  = nameIndex;
		}

		public string Name {
			get {return ((ConstantPoolUtf8Item) ConstantPool [nameIndex]).Value;}
		}

		static Dictionary<Type, string> AttributeNames = new Dictionary<Type, string> {
			{ typeof (CodeAttribute),                   Code },
			{ typeof (ConstantValueAttribute),          ConstantValue },
			{ typeof (DeprecatedAttribute),             Deprecated },
			{ typeof (EnclosingMethodAttribute),        EnclosingMethod },
			{ typeof (ExceptionsAttribute),             Exceptions },
			{ typeof (InnerClassesAttribute),           InnerClasses },
			{ typeof (LocalVariableTableAttribute),     LocalVariableTable },
			{ typeof (MethodParametersAttribute),       MethodParameters },
			{ typeof (ModuleAttribute),                 Module },
			{ typeof (ModulePackagesAttribute),         ModulePackages },
			{ typeof (RecordAttribute),                 Record },
			{ typeof (RuntimeVisibleAnnotationsAttribute),		RuntimeVisibleAnnotations },
			{ typeof (RuntimeInvisibleAnnotationsAttribute),	RuntimeInvisibleAnnotations },
			{ typeof (RuntimeVisibleParameterAnnotationsAttribute),		RuntimeVisibleParameterAnnotations },
			{ typeof (RuntimeInvisibleParameterAnnotationsAttribute),	RuntimeInvisibleParameterAnnotations },
			{ typeof (RuntimeVisibleTypeAnnotationsAttribute),	RuntimeVisibleTypeAnnotations },
			{ typeof (RuntimeInvisibleTypeAnnotationsAttribute),	RuntimeInvisibleTypeAnnotations },
			{ typeof (SignatureAttribute),              Signature },
			{ typeof (SourceFileAttribute),             SourceFile },
			{ typeof (StackMapTableAttribute),          StackMapTable },
		};

		internal static string GetAttributeName<T>()
		{
			string? value;
			if (AttributeNames.TryGetValue (typeof(T), out value)) {
				return value;
			}
			throw new InvalidOperationException ("No known name for type: " + typeof(T).Name);
		}

		public static AttributeInfo CreateFromStream (ConstantPool constantPool, Stream stream)
		{
			var nameIndex   = stream.ReadNetworkUInt16 ();
			var constant = constantPool [nameIndex];
			var name        = ((ConstantPoolUtf8Item) constantPool [nameIndex]).Value;
			var attr        = CreateAttribute (name, constantPool, nameIndex, stream);
			return attr;
		}

		static AttributeInfo CreateAttribute (string name, ConstantPool constantPool, ushort nameIndex, Stream stream)
		{
			switch (name) {
			case Code:                  return new CodeAttribute (constantPool, nameIndex, stream);
			case ConstantValue:         return new ConstantValueAttribute (constantPool, nameIndex, stream);
			case Deprecated:            return new DeprecatedAttribute (constantPool, nameIndex, stream);
			case EnclosingMethod:       return new EnclosingMethodAttribute (constantPool, nameIndex, stream);
			case Exceptions:            return new ExceptionsAttribute (constantPool, nameIndex, stream);
			case InnerClasses:          return new InnerClassesAttribute (constantPool, nameIndex, stream);
			case LocalVariableTable:    return new LocalVariableTableAttribute (constantPool, nameIndex, stream);
			case MethodParameters:      return new MethodParametersAttribute (constantPool, nameIndex, stream);
			case Module:                return new ModuleAttribute (constantPool, nameIndex, stream);
			case ModulePackages:        return new ModulePackagesAttribute (constantPool, nameIndex, stream);
			case Record:                return new RecordAttribute (constantPool, nameIndex, stream);
			case RuntimeVisibleAnnotations:		return new RuntimeVisibleAnnotationsAttribute (constantPool, nameIndex, stream);
			case RuntimeInvisibleAnnotations:	return new RuntimeInvisibleAnnotationsAttribute (constantPool, nameIndex, stream);
			case RuntimeVisibleParameterAnnotations:	return new RuntimeVisibleParameterAnnotationsAttribute (constantPool, nameIndex, stream);
			case RuntimeInvisibleParameterAnnotations:	return new RuntimeInvisibleParameterAnnotationsAttribute (constantPool, nameIndex, stream);
			case RuntimeVisibleTypeAnnotations:	return new RuntimeVisibleTypeAnnotationsAttribute (constantPool, nameIndex, stream);
			case RuntimeInvisibleTypeAnnotations:	return new RuntimeInvisibleTypeAnnotationsAttribute (constantPool, nameIndex, stream);
			case Signature:             return new SignatureAttribute (constantPool, nameIndex, stream);
			case SourceFile:            return new SourceFileAttribute (constantPool, nameIndex, stream);
			case StackMapTable:         return new StackMapTableAttribute (constantPool, nameIndex, stream);
			default:                    return new UnknownAttribute (constantPool, nameIndex, stream);
			}
		}
	}

	// http://docs.oracle.com/javase/specs/jvms/se7/html/jvms-4.html#jvms-4.7.3
	public sealed class CodeAttribute : AttributeInfo {

		public byte[]       ByteCode;
		public ushort       MaxStack;
		public ushort       MaxLocals;

		public AttributeCollection  Attributes          {get; private set;}

		public Collection<CodeExceptionTableEntry>   ExceptionTable = new Collection<CodeExceptionTableEntry> ();

		public CodeAttribute (ConstantPool constantPool, ushort nameIndex, Stream stream)
			: base (constantPool, nameIndex, stream)
		{
			var length  = stream.ReadNetworkUInt32 ();
			MaxStack    = stream.ReadNetworkUInt16 ();
			MaxLocals   = stream.ReadNetworkUInt16 ();

			var code_length = stream.ReadNetworkUInt32 ();
			var code        = new byte[code_length];
			for (int i = 0; i < code.Length; ++i)
				code [i] = stream.ReadNetworkByte ();
			ByteCode = code;

			var exception_table_length  = stream.ReadNetworkUInt16 ();
			for (int i = 0; i < exception_table_length; ++i) {
				var ex  = new CodeExceptionTableEntry (constantPool) {
					StartPC     = stream.ReadNetworkUInt16 (),
					EndPC       = stream.ReadNetworkUInt16 (),
					HandlerPC   = stream.ReadNetworkUInt16 (),
					catchType  = stream.ReadNetworkUInt16 (),
				};
				ExceptionTable.Add (ex);
			}

			Attributes  = new AttributeCollection (constantPool, stream);
		}

		public override string ToString ()
		{
			var sb = new StringBuilder ("Code(")
				.Append (ByteCode.Length);
			foreach (var attr in Attributes) {
				sb.Append (", ").Append (attr);
			}
			sb.Append (")");
			return sb.ToString ();
		}
	}

	public sealed class CodeExceptionTableEntry {
		public      ushort          StartPC;
		public      ushort          EndPC;
		public      ushort          HandlerPC;
		internal    ushort          catchType;

		public      ConstantPool    ConstantPool    {get; private set;}

		public CodeExceptionTableEntry (ConstantPool constantPool)
		{
			ArgumentNullException.ThrowIfNull (constantPool);

			ConstantPool    = constantPool;
		}

		public ConstantPoolClassItem    CatchType {
			get {return (ConstantPoolClassItem) ConstantPool [catchType];}
		}
	}

	// http://docs.oracle.com/javase/specs/jvms/se7/html/jvms-4.html#jvms-4.7.2
	public sealed class ConstantValueAttribute : AttributeInfo {

		ushort constantValueIndex;

		public ConstantValueAttribute (ConstantPool constantPool, ushort nameIndex, Stream stream)
			: base (constantPool, nameIndex, stream)
		{
			var length = stream.ReadNetworkUInt32 ();
			Debug.Assert (length == 2);
			constantValueIndex = stream.ReadNetworkUInt16 ();
		}

		public ConstantPoolItem Constant {
			get {return ConstantPool [constantValueIndex];}
		}

		public override string ToString ()
		{
			return string.Format (CultureInfo.InvariantCulture, "ConstantValue({0})", Constant);
		}
	}

	// http://docs.oracle.com/javase/specs/jvms/se7/html/jvms-4.html#jvms-4.7.15
	public sealed class DeprecatedAttribute : AttributeInfo {

		public DeprecatedAttribute (ConstantPool constantPool, ushort nameIndex, Stream stream)
			: base (constantPool, nameIndex, stream)
		{
			var length = stream.ReadNetworkUInt32 ();
			Debug.Assert (length == 0);
		}

		public override string ToString ()
		{
			return "Deprecated";
		}
	}

	// https://docs.oracle.com/javase/specs/jvms/se7/html/jvms-4.html#jvms-4.7.7
	public sealed class EnclosingMethodAttribute : AttributeInfo {

		ushort classIndex, methodIndex;

		public ConstantPoolClassItem            Class {
			get {return (ConstantPoolClassItem) ConstantPool [classIndex];}
		}

		public ConstantPoolNameAndTypeItem?     Method {
			get {return methodIndex == 0 ? null : (ConstantPoolNameAndTypeItem) ConstantPool [methodIndex];}
		}

		public EnclosingMethodAttribute (ConstantPool constantPool, ushort nameIndex, Stream stream)
			: base (constantPool, nameIndex, stream)
		{
			var length      = stream.ReadNetworkUInt32 ();
			classIndex      = stream.ReadNetworkUInt16 ();
			methodIndex     = stream.ReadNetworkUInt16 ();
		}

		public override string ToString ()
		{
			return $"EnclosingMethod({Class}, {Method})";
		}
	}

	// http://docs.oracle.com/javase/specs/jvms/se7/html/jvms-4.html#jvms-4.7.5
	public sealed class ExceptionsAttribute : AttributeInfo {

		List<ushort>        exceptions  = new List<ushort> ();

		public ExceptionsAttribute (ConstantPool constantPool, ushort nameIndex, Stream stream)
			: base (constantPool, nameIndex, stream)
		{
			var length                  = stream.ReadNetworkUInt32 ();
			var number_of_exceptions    = stream.ReadNetworkUInt16 ();
			for (int i = 0; i < number_of_exceptions; ++i) {
				exceptions.Add (stream.ReadNetworkUInt16 ());
			}
		}

		public IEnumerable<ConstantPoolClassItem> CheckedExceptions {
			get {return exceptions.Select (c => (ConstantPoolClassItem) ConstantPool [c]);}
		}

		public override string ToString ()
		{
			var sb = new StringBuilder ("Exceptions(");
			bool first = true;
			foreach (var e in CheckedExceptions) {
				if (!first)
					sb.Append (", ");
				first = false;
				sb.Append (e.Name.Value);
			}
			sb.Append (")");
			return sb.ToString ();
		}
	}

	// http://docs.oracle.com/javase/specs/jvms/se7/html/jvms-4.html#jvms-4.7.6
	public sealed class InnerClassesAttribute : AttributeInfo {

		public  Collection<InnerClassInfo>  Classes     = new Collection<InnerClassInfo> ();

		public InnerClassesAttribute (ConstantPool constantPool, ushort nameIndex, Stream stream)
			: base (constantPool, nameIndex, stream)
		{
			var length              = stream.ReadNetworkUInt32 ();
			var number_of_classes   = stream.ReadNetworkUInt16 ();
			for (int i = 0; i < number_of_classes; ++i) {
				var info = new InnerClassInfo (ConstantPool) {
					innerClassInfoIndex     = stream.ReadNetworkUInt16 (),
					outerClassInfoIndex     = stream.ReadNetworkUInt16 (),
					innerNameIndex          = stream.ReadNetworkUInt16 (),
					InnerClassAccessFlags   = (ClassAccessFlags) stream.ReadNetworkUInt16 (),
				};
				Classes.Add (info);
			}
		}

		public override string ToString ()
		{
			return string.Format (CultureInfo.InvariantCulture, "InnerClasses(Count={0}{1}{2})",
					Classes.Count,
					Classes.Count == 0 ? "" : ", ",
					string.Join (", ", Classes));
		}
	}

	public sealed class InnerClassInfo {

		internal    ushort              innerClassInfoIndex;
		internal    ushort              outerClassInfoIndex;
		internal    ushort              innerNameIndex;
		public      ClassAccessFlags    InnerClassAccessFlags;

		public      ConstantPool        ConstantPool            {get; private set;}

		public InnerClassInfo (ConstantPool constantPool)
		{
			ArgumentNullException.ThrowIfNull (constantPool);

			ConstantPool    = constantPool;
		}

		public ConstantPoolClassItem InnerClass {
			get {return (ConstantPoolClassItem) ConstantPool [innerClassInfoIndex];}
		}

		public ConstantPoolClassItem OuterClass {
			get {return (ConstantPoolClassItem) ConstantPool [outerClassInfoIndex];}
		}

		public string? InnerName {
			get {
				if (innerNameIndex == 0)
					// anonymous class
					return null;
				return ((ConstantPoolUtf8Item) ConstantPool [innerNameIndex]).Value;
			}
		}

		public string? OuterClassName => OuterClass?.Name?.Value;

		public override string ToString ()
		{
			return string.Format (CultureInfo.InvariantCulture, "InnerClass(InnerClass='{0}', OuterClass='{1}', InnerName='{2}', InnerClassAccessFlags={3})",
				InnerClass?.Name?.Value, OuterClass?.Name?.Value, InnerName, InnerClassAccessFlags);
		}
	}

	// http://docs.oracle.com/javase/specs/jvms/se7/html/jvms-4.html#jvms-4.7.13
	public sealed class LocalVariableTableAttribute : AttributeInfo {

		public  Collection<LocalVariableTableEntry> LocalVariables  = new Collection<LocalVariableTableEntry> ();

		public LocalVariableTableAttribute (ConstantPool constantPool, ushort nameIndex, Stream stream)
			: base (constantPool, nameIndex, stream)
		{
			var length                      = stream.ReadNetworkUInt32 ();
			var local_variable_table_length = stream.ReadNetworkUInt16 ();
			for (int i = 0; i < local_variable_table_length; ++i) {
				var entry = new LocalVariableTableEntry (constantPool) {
					StartPC         = stream.ReadNetworkUInt16 (),
					Length          = stream.ReadNetworkUInt16 (),
					nameIndex       = stream.ReadNetworkUInt16 (),
					descriptorIndex = stream.ReadNetworkUInt16 (),
					Index           = stream.ReadNetworkUInt16 (),
				};
				LocalVariables.Add (entry);
			}
		}

		public override string ToString ()
		{
			if (LocalVariables.Count == 0)
				return "LocalVariableTableAttribute()";
			var sb = new StringBuilder ("LocalVariableTableAttribute(");
			sb.Append (LocalVariables [0]);
			for (int i = 1; i < LocalVariables.Count; ++i)
				sb.Append (", ").Append (LocalVariables [i]);
			sb.Append (")");
			return sb.ToString ();
		}
	}

	public sealed class LocalVariableTableEntry {
		public      ushort          StartPC;
		public      ushort          Length;
		internal    ushort          nameIndex;
		internal    ushort          descriptorIndex;
		public      ushort          Index;

		public      ConstantPool    ConstantPool    {get; private set;}

		public LocalVariableTableEntry (ConstantPool constantPool)
		{
			ArgumentNullException.ThrowIfNull (constantPool);

			ConstantPool    = constantPool;
		}

		public string Name {
			get {return ((ConstantPoolUtf8Item) ConstantPool [nameIndex]).Value;}
		}

		public string Descriptor {
			get {return ((ConstantPoolUtf8Item) ConstantPool [descriptorIndex]).Value;}
		}

		public override string ToString ()
		{
			return $"LocalVariableTableEntry(Name='{Name}', Descriptor='{Descriptor}', StartPC={StartPC}, Index={Index})";
		}
	}

	public sealed class MethodParameterInfo {

		internal    ushort                          nameIndex;
		public      MethodParameterAccessFlags      AccessFlags;

		public      ConstantPool                    ConstantPool {get; private set;}

		public MethodParameterInfo (ConstantPool constantPool)
		{
			ConstantPool    = constantPool;
		}

		public string? Name {
			get {
				if (nameIndex == 0)
					return null;
				return ((ConstantPoolUtf8Item) ConstantPool [nameIndex]).Value;
			}
		}

		public override string ToString ()
		{
			return string.Format (CultureInfo.InvariantCulture, "MethodParameterInfo(Name='{0}', AccessFlags={1})", Name, AccessFlags);
		}
	}

	// https://docs.oracle.com/javase/specs/jvms/se8/html/jvms-4.html#jvms-4.7.24
	public sealed class MethodParametersAttribute : AttributeInfo {

		List<MethodParameterInfo>   parameters;

		public  IList<MethodParameterInfo>  ParameterInfo {
			get {return parameters;}
		}

		public MethodParametersAttribute (ConstantPool constantPool, ushort nameIndex, Stream stream)
			: base (constantPool, nameIndex, stream)
		{
			var length  = stream.ReadNetworkUInt32 ();
			var count   = stream.ReadNetworkByte ();
			Debug.Assert (
					length == (checked ((count * 4) + 1)),
					$"Unexpected `MethodParameters` length; expected {(count*4)+1}, got {length}!");
			parameters  = new List<MethodParameterInfo> (count);
			for (int i = 0; i < count; ++i) {
				var pNameIndex  = stream.ReadNetworkUInt16 ();
				var accessFlags = stream.ReadNetworkUInt16 ();
				var p           = new MethodParameterInfo (constantPool) {
					nameIndex   = pNameIndex,
					AccessFlags = (MethodParameterAccessFlags) accessFlags,
				};
				parameters.Add (p);
			}
		}

		public override string ToString ()
		{
			if (parameters.Count == 0)
				return "MethodParametersAttribute()";
			var sb = new StringBuilder ("MethodParametersAttribute(");
			sb.Append (parameters [0]);
			for (int i = 1; i < parameters.Count; ++i)
				sb.Append (", ").Append (parameters [i]);
			sb.Append (")");
			return sb.ToString ();
		}
	}

	// https://docs.oracle.com/javase/specs/jvms/se11/html/jvms-4.html#jvms-4.7.25
	public sealed class ModuleAttribute : AttributeInfo
	{
		ushort	moduleNameIndex;
		public  string          ModuleName {
			get {return ((ConstantPoolModuleItem) ConstantPool [moduleNameIndex]).Name.Value;}
		}

		public  ModuleFlags     ModuleFlags { get; private set; }

		ushort  moduleVersionIndex;
		public string? ModuleVersion {
			get {return ((ConstantPoolUtf8Item) ConstantPool [moduleVersionIndex])?.Value;}
		}

		public  Collection<ModuleRequiresInfo>          Requires {get;} = new ();
		public  Collection<ModuleExportsPackageInfo>    Exports {get;}  = new ();
		public  Collection<ModuleOpensPackageInfo>      Opens {get;}    = new ();
		public  Collection<ConstantPoolClassItem>       Uses {get;}     = new ();
		public  Collection<ModuleProvidesInfo>          Provides {get;} = new ();

		public ModuleAttribute (ConstantPool constantPool, ushort nameIndex, Stream stream)
			: base (constantPool, nameIndex, stream)
		{
			var attribute_length        = stream.ReadNetworkUInt32 ();

			moduleNameIndex             = stream.ReadNetworkUInt16 ();
			ModuleFlags                 = (ModuleFlags) stream.ReadNetworkUInt16 ();
			moduleVersionIndex          = stream.ReadNetworkUInt16 ();

			var requires_count          = stream.ReadNetworkUInt16 ();
			for (int i = 0; i < requires_count; ++i) {
				Requires.Add (new ModuleRequiresInfo (constantPool, stream));
			}

			var exports_count           = stream.ReadNetworkUInt16 ();
			for (int i = 0; i < exports_count; ++i) {
				Exports.Add (new ModuleExportsPackageInfo (constantPool, stream));
			}

			var opens_count             = stream.ReadNetworkUInt16 ();
			for (int i = 0; i < opens_count; ++i) {
				Opens.Add (new ModuleOpensPackageInfo (constantPool, stream));
			}

			var uses_count              = stream.ReadNetworkUInt16 ();
			for (int i = 0; i < uses_count; ++i) {
				var uses_index = stream.ReadNetworkUInt16 ();
				Uses.Add ((ConstantPoolClassItem) constantPool [uses_index]);
			}

			var provides_count          = stream.ReadNetworkUInt16 ();
			for (int i = 0; i < provides_count; ++i) {
				Provides.Add (new ModuleProvidesInfo (constantPool, stream));
			}
		}

		public override string ToString ()
		{
			var s = new StringBuilder ()
				.Append ("Module(").AppendLine ()
				.Append ("  ").Append (nameof (ModuleName)).Append ("='").Append (ModuleName).AppendLine ("', ")
				.Append ("  ").Append (nameof (ModuleVersion)).Append ("='").Append (ModuleVersion).Append ("'");
			AppendString (s, nameof (Requires), Requires);
			AppendString (s, nameof (Exports), Exports);
			AppendString (s, nameof (Opens), Opens);
			AppendString (s, nameof (Uses), Uses.Select (u => $"UsesService({u.Name})").ToList ());
			AppendString (s, nameof (Provides), Provides);
			s.Append (")");

			return s.ToString ();
		}

		static StringBuilder AppendString<T> (StringBuilder s, string collectionName, IList<T> items)
		{
			if (items.Count == 0) {
				return s;
			}
			s.AppendLine (",");
			s.Append ("  ").Append (collectionName).AppendLine ("={");
			s.Append ("    ").Append (items [0]);
			for (int i = 1; i < items.Count; ++i) {
				s.AppendLine (",");
				s.Append ("    ");
				s.Append (items [i]);
			}
			return s.Append ("}");
		}
	}

	// https://docs.oracle.com/javase/specs/jvms/se11/html/jvms-4.html#jvms-4.7.26
	public sealed class ModulePackagesAttribute : AttributeInfo {
		public  Collection<ConstantPoolPackageItem>     Packages    {get;} = new ();

		public ModulePackagesAttribute (ConstantPool constantPool, ushort nameIndex, Stream stream)
			: base (constantPool, nameIndex, stream)
		{
			var attribute_length    = stream.ReadNetworkUInt32 ();

			var package_count       = stream.ReadNetworkUInt16 ();
			for (int i = 0; i < package_count; ++i) {
				var package_index = stream.ReadNetworkUInt16 ();
				Packages.Add ((ConstantPoolPackageItem) constantPool [package_index]);
			}
		}

		public override string ToString ()
		{
			return $"ModulePackages({{{string.Join (", ", Packages.Select (p => p.Name.Value))}}})";
		}
	}

	// https://docs.oracle.com/javase/specs/jvms/se16/html/jvms-4.html#jvms-4.7.30
	public sealed class RecordAttribute : AttributeInfo {
		public  Collection<RecordComponentInfo>     Components  {get;} = new ();

		public RecordAttribute (ConstantPool constantPool, ushort nameIndex, Stream stream)
			: base (constantPool, nameIndex, stream)
		{
			var attribute_length    = stream.ReadNetworkUInt32 ();

			var components_count    = stream.ReadNetworkUInt16 ();
			for (int i = 0; i < components_count; ++i) {
				Components.Add (new RecordComponentInfo (constantPool, stream));
			}
		}

		public override string ToString ()
		{
			return $"Record({string.Join (", ", Components)})";
		}
	}

	public sealed class RecordComponentInfo {
		ushort  nameIndex;
		ushort  descriptorIndex;

		public  ConstantPool        ConstantPool    {get;}
		public  AttributeCollection Attributes      {get;}

		public  string  Name {
			get {return ((ConstantPoolUtf8Item) ConstantPool [nameIndex]).Value;}
		}

		public  string  Descriptor {
			get {return ((ConstantPoolUtf8Item) ConstantPool [descriptorIndex]).Value;}
		}

		public RecordComponentInfo (ConstantPool constantPool, Stream stream)
		{
			ConstantPool    = constantPool;
			nameIndex       = stream.ReadNetworkUInt16 ();
			descriptorIndex = stream.ReadNetworkUInt16 ();
			Attributes      = new AttributeCollection (constantPool, stream);
		}

		public override string ToString ()
		{
			return $"RecordComponent(Name='{Name}', Descriptor='{Descriptor}')";
		}
	}

	// https://docs.oracle.com/javase/specs/jvms/se7/html/jvms-4.html#jvms-4.7.16
	public sealed class RuntimeVisibleAnnotationsAttribute : AttributeInfo
	{

		public IList<Annotation> Annotations { get; } = new List<Annotation> ();

		public RuntimeVisibleAnnotationsAttribute (ConstantPool constantPool, ushort nameIndex, Stream stream)
			: base (constantPool, nameIndex, stream)
		{
			var length = stream.ReadNetworkUInt32 ();
			var count = stream.ReadNetworkUInt16 ();

			for (int i = 0; i < count; ++i) {
				Annotations.Add (new Annotation (constantPool, stream));
			}
		}

		public override string ToString ()
		{
			var annotations = string.Join (", ", Annotations.Select (v => v.ToString ()));
			return $"RuntimeVisibleAnnotations({annotations})";
		}
	}

	// https://docs.oracle.com/javase/specs/jvms/se7/html/jvms-4.html#jvms-4.7.17
	public sealed class RuntimeInvisibleAnnotationsAttribute : AttributeInfo
	{
		public IList<Annotation> Annotations { get; } = new List<Annotation> ();

		public RuntimeInvisibleAnnotationsAttribute (ConstantPool constantPool, ushort nameIndex, Stream stream)
			: base (constantPool, nameIndex, stream)
		{
			var length = stream.ReadNetworkUInt32 ();
			var count = stream.ReadNetworkUInt16 ();

			for (int i = 0; i < count; ++i) {
				var a = new Annotation (constantPool, stream);
				Annotations.Add (a);
			}
		}

		public override string ToString ()
		{
			var annotations = string.Join (", ", Annotations.Select (v => v.ToString ()));
			return $"RuntimeInvisibleAnnotations({annotations})";
		}
	}


	// https://docs.oracle.com/javase/specs/jvms/se8/html/jvms-4.html#jvms-4.7.18
	public sealed class RuntimeVisibleParameterAnnotationsAttribute : AttributeInfo
	{
		public IList<ParameterAnnotation> Annotations { get; } = new List<ParameterAnnotation> ();

		public RuntimeVisibleParameterAnnotationsAttribute (ConstantPool constantPool, ushort nameIndex, Stream stream)
			: base (constantPool, nameIndex, stream)
		{
			var length = stream.ReadNetworkUInt32 ();
			var param_count = stream.ReadNetworkByte ();

			for (var i = 0; i < param_count; ++i) {
				var a = new ParameterAnnotation (constantPool, stream, i);
				Annotations.Add (a);
			}
		}

		public override string ToString ()
		{
			var annotations = string.Join (", ", Annotations.Select (v => v.ToString ()));
			return $"RuntimeVisibleParameterAnnotationsAttribute({annotations})";
		}
	}


	// https://docs.oracle.com/javase/specs/jvms/se7/html/jvms-4.html#jvms-4.7.19
	public sealed class RuntimeInvisibleParameterAnnotationsAttribute : AttributeInfo
	{
		public IList<ParameterAnnotation> Annotations { get; } = new List<ParameterAnnotation> ();

		public RuntimeInvisibleParameterAnnotationsAttribute (ConstantPool constantPool, ushort nameIndex, Stream stream)
			: base (constantPool, nameIndex, stream)
		{
			var length = stream.ReadNetworkUInt32 ();
			var param_count = stream.ReadNetworkByte ();

			for (var i = 0; i < param_count; ++i) {
				var a = new ParameterAnnotation (constantPool, stream, i);
				Annotations.Add (a);
			}
		}

		public override string ToString ()
		{
			var annotations = string.Join (", ", Annotations.Select (v => v.ToString ()));
			return $"RuntimeInvisibleParameterAnnotationsAttribute({annotations})";
		}
	}

	// https://docs.oracle.com/javase/specs/jvms/se8/html/jvms-4.html#jvms-4.7.20
	public sealed class RuntimeVisibleTypeAnnotationsAttribute : AttributeInfo
	{
		public IList<TypeAnnotation> Annotations { get; } = new List<TypeAnnotation> ();

		public RuntimeVisibleTypeAnnotationsAttribute (ConstantPool constantPool, ushort nameIndex, Stream stream)
			: base (constantPool, nameIndex, stream)
		{
			var length = stream.ReadNetworkUInt32 ();
			var count = stream.ReadNetworkUInt16 ();

			for (int i = 0; i < count; ++i) {
				Annotations.Add (new TypeAnnotation (constantPool, stream));
			}
		}

		public override string ToString ()
		{
			var annotations = string.Join (", ", Annotations.Select (v => v.ToString ()));
			return $"RuntimeVisibleTypeAnnotations({annotations})";
		}
	}

	// https://docs.oracle.com/javase/specs/jvms/se8/html/jvms-4.html#jvms-4.7.21
	public sealed class RuntimeInvisibleTypeAnnotationsAttribute : AttributeInfo
	{
		public IList<TypeAnnotation> Annotations { get; } = new List<TypeAnnotation> ();

		public RuntimeInvisibleTypeAnnotationsAttribute (ConstantPool constantPool, ushort nameIndex, Stream stream)
			: base (constantPool, nameIndex, stream)
		{
			var length = stream.ReadNetworkUInt32 ();
			var count = stream.ReadNetworkUInt16 ();

			for (int i = 0; i < count; ++i) {
				Annotations.Add (new TypeAnnotation (constantPool, stream));
			}
		}

		public override string ToString ()
		{
			var annotations = string.Join (", ", Annotations.Select (v => v.ToString ()));
			return $"RuntimeInvisibleTypeAnnotations({annotations})";
		}
	}

	// http://docs.oracle.com/javase/specs/jvms/se7/html/jvms-4.html#jvms-4.7.9
	public sealed class SignatureAttribute : AttributeInfo {

		ushort      signatureIndex;

		public SignatureAttribute (ConstantPool constantPool, ushort nameIndex, Stream stream)
			: base (constantPool, nameIndex, stream)
		{
			var length      = stream.ReadNetworkUInt32 ();
			Debug.Assert (length == 2);
			signatureIndex  = stream.ReadNetworkUInt16 ();
		}

		public string Value {
			get {return ((ConstantPoolUtf8Item) ConstantPool [signatureIndex]).Value;}
		}

		public override string ToString ()
		{
			return string.Format (CultureInfo.InvariantCulture, "Signature({0})", Value);
		}
	}

	// https://docs.oracle.com/javase/specs/jvms/se7/html/jvms-4.html#jvms-4.7.10
	public sealed class SourceFileAttribute : AttributeInfo {

		ushort sourceFileIndex;

		public  string          FileName {
			get {return ((ConstantPoolUtf8Item) ConstantPool [sourceFileIndex]).Value;}
		}

		public SourceFileAttribute (ConstantPool constantPool, ushort nameIndex, Stream stream)
			: base (constantPool, nameIndex, stream)
		{
			var length      = stream.ReadNetworkUInt32 ();
			sourceFileIndex = stream.ReadNetworkUInt16 ();
		}

		public override string ToString ()
		{
			return $"SourceFile('{FileName}')";
		}
	}


	// http://docs.oracle.com/javase/specs/jvms/se7/html/jvms-4.html#jvms-4.7.4
	public sealed class StackMapTableAttribute : AttributeInfo {

		public  byte[]  Data;

		public StackMapTableAttribute (ConstantPool constantPool, ushort nameIndex, Stream stream)
			: base (constantPool, nameIndex, stream)
		{
			var length      = stream.ReadNetworkUInt32 ();
			var data        = new byte[length];
			for (int i = 0; i < data.Length; ++i)
				data [i] = stream.ReadNetworkByte ();
			Data = data;
		}
	}

	public sealed class UnknownAttribute : AttributeInfo {

		public UnknownAttribute (ConstantPool constantPool, ushort nameIndex, Stream stream)
			: base (constantPool, nameIndex, stream)
		{
			var length      = stream.ReadNetworkUInt32 ();
			var data        = new byte[length];
			for (int i = 0; i < data.Length; ++i)
				data [i] = stream.ReadNetworkByte ();
			Data = data;
		}

		public readonly byte[] Data;

		public override string ToString ()
		{
			return string.Format (CultureInfo.InvariantCulture, "Unknown[{0}]({1})", Name, Data.Length);
		}
	}
}
