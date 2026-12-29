using System;
using System.Linq;
using Java.Interop.Tools.Generator;
using Java.Interop.Tools.JavaCallableWrappers;
using MonoDroid.Generation.Utilities;

namespace MonoDroid.Generation
{
	public class Method : MethodBase
	{
		bool is_override;

		public Method (GenBase declaringType) : base (declaringType)
		{
		}

		public string ArgsType { get; set; }
		public string CustomAttributes { get; set; }
		public string EventName { get; set; }
		public bool GenerateAsyncWrapper { get; set; }
		public bool GenerateDispatchingSetter { get; set; }
		public bool IsAbstract { get; set; }
		public bool IsAbstractOverride { get; set; }
		public bool IsCompatVirtualMethod { get; set; }
		public bool IsFinal { get; set; }
		public bool IsInterfaceDefaultMethod { get; set; }
		public bool IsKotlinDeprecatedAlias =>
			IsDeprecatedError && JavaName.StartsWith ("-deprecated_", StringComparison.Ordinal);
		public Method OverriddenInterfaceMethod { get; set; }
		public bool IsReturnEnumified { get; set; }
		public bool IsStatic { get; set; }
		public bool IsVirtual { get; set; }
		internal bool IsSetterAllowNull { get; set; }
		public string JavaName { get; set; }
		// The `jni-signature` of the Java method in the API description, before metadata fixups.
		public string ApiJniSignature { get; set; }
		public string JniSignatureOverride { get; set; }
		public string ManagedOverride { get; set; }
		public string ManagedReturn { get; set; }
		public string KotlinInlineClassReturnJniType { get; set; }
		public bool KotlinInlineClassReturnNullable { get; set; }
		// Kotlin result type of a `suspend` function (e.g. `kotlin/Int?`), or null.
		public string KotlinSuspendReturnType { get; set; }
		// Kotlin element type of a `Flow<T>` return type (e.g. `kotlin/Int`), or null.
		public string KotlinFlowElementType { get; set; }
		public string KotlinChannelElementType { get; set; }
		public string KotlinReturnTypeArguments { get; set; }
		public bool KotlinReturnTypeNullable { get; set; }
		// A static Kotlin extension function, whose first parameter is the receiver.
		public bool IsKotlinExtension { get; set; }
		internal string KotlinExtensionReceiverType { get; set; }
		// Kotlin name of the extension property that this accessor belongs to (for example `label`), or null.
		public string KotlinExtensionProperty { get; set; }
		public string KotlinExtensionPropertyId { get; set; }
		// Kotlin name of an `operator fun` member (for example `plus`), or null.
		public string KotlinOperator { get; set; }
		public string PropertyNameOverride { get; set; }
		// The accessor of a Java record component, for example `x ()` of `record Point (int x)`.
		public bool IsRecordAccessor { get; set; }
		public string Return { get; set; }
		public bool ReturnNotNull { get; set; }
		public ReturnValue RetVal { get; set; }
		public int SourceApiLevel { get; set; }
		public string ExplicitInterface { get; set; }

		// it used to be private though...
		internal string AdjustedName => IsReturnCharSequence ? Name + "Formatted" : Name;

		public bool Asyncify {
			get {
				if (IsOverride)
					return false;

				return GenerateAsyncWrapper;
			}
		}

		public string AutoDetectEnumifiedOverrideReturn (AncestorDescendantCache cache)
		{
			if (RetVal.FullName != "int")
				return null;

			var classes = cache.GetAncestorsAndDescendants (DeclaringType);
			classes = classes.Concat (classes.SelectMany (x => x.GetAllImplementedInterfaces ()));

			foreach (var t in classes) {
				foreach (var candidate in t.GetAllMethods ().Where (m => m.Name == Name && m.Parameters.Count == Parameters.Count)) {
					if (JniSignature != candidate.JniSignature)
						continue;
					if (candidate.IsReturnEnumified)
						RetVal.SetGeneratedEnumType (candidate.RetVal.FullName);
				}
			}
			return null;
		}

		public bool CanAdd {
			get {
				return Name.Length > 3 && Name.StartsWith ("Add", StringComparison.Ordinal) && Name.EndsWith ("Listener", StringComparison.Ordinal) &&  IsVoid &&
					(Parameters.Count == 1 || (Parameters.Count == 2 && Parameters [1].Type == "Android.OS.Handler")) &&
					!(Parameters [0].IsArray);
			}
		}

		public bool CanGet {
			get {
				return Parameters.Count == 0 &&
					!IsVoid && !RetVal.IsArray &&
					(IsRecordAccessor || HasGetterName);
			}
		}

		// `getX ()`, `hasX ()`, or `isX ()`: a property getter even when it is not a record accessor.
		internal bool HasGetterName =>
			HasGetPrefix ||
			(Name.Length > 4 && Name.StartsWith ("Has", StringComparison.Ordinal) && char.IsUpper (Name [3]) && RetVal.JavaName == "boolean") ||
			(Name.Length > 3 && Name.StartsWith ("Is", StringComparison.Ordinal) && char.IsUpper (Name [2]) && RetVal.JavaName == "boolean");

		bool HasGetPrefix => Name.Length > 4 && Name.StartsWith ("Get", StringComparison.Ordinal) && char.IsUpper (Name [3]);

		public bool CanSet {
			get {
				return Name.Length > 3 && Name.StartsWith ("Set", StringComparison.Ordinal) && Parameters.Count == 1 && IsVoid &&
					!(Parameters [0].IsArray);
			}
		}

		internal string CalculateEventName (Func<string, bool> checkNameDuplicate)
		{
			string event_name = EventName;
			if (event_name == null) {
				var trimSize = Name.EndsWith ("Listener", StringComparison.Ordinal) ? 8 : 0;
				event_name = Name.Substring (0, Name.Length - trimSize).Substring (3);
				if (event_name.StartsWith ("On", StringComparison.Ordinal))
					event_name = event_name.Substring (2);
				if (checkNameDuplicate (event_name))
					event_name += "Event";
			}
			return event_name;
		}

		public bool CanHaveStringOverload => IsReturnCharSequence || Parameters.HasCharSequence;

		public Method Clone (GenBase declaringType)
		{
			var clone = new Method (declaringType);

			// MethodBase
			clone.Annotation = Annotation;
			clone.ApiAvailableSince = ApiAvailableSince;
			clone.AssemblyName = AssemblyName;
			clone.Deprecated = Deprecated;
			clone.DeprecatedSince = DeprecatedSince;
			clone.IsDeprecatedError = IsDeprecatedError;
			clone.ExperimentalId = ExperimentalId;
			clone.ExperimentalMessage = ExperimentalMessage;
			clone.IsAcw = IsAcw;
			clone.Name = Name;
			clone.Visibility = Visibility;
			clone.LineNumber = LineNumber;
			clone.LinePosition = LinePosition;
			clone.SourceFile = SourceFile;
			clone.JavadocInfo = JavadocInfo;

			if (GenericArguments != null) {
				if (clone.GenericArguments is null)
					clone.GenericArguments = new GenericParameterDefinitionList ();

				foreach (var ga in GenericArguments)
					clone.GenericArguments.Add (ga.Clone ());
			}

			foreach (var p in Parameters)
				clone.Parameters.Add (p.Clone ());

			// Method
			clone.ArgsType = ArgsType;
			clone.CustomAttributes = CustomAttributes;
			clone.EventName = EventName;
			clone.GenerateAsyncWrapper = GenerateAsyncWrapper;
			clone.GenerateDispatchingSetter = GenerateDispatchingSetter;
			clone.IsAbstract = IsAbstract;
			clone.IsAbstractOverride = IsAbstractOverride;
			clone.IsFinal = IsFinal;
			clone.IsInterfaceDefaultMethod = IsInterfaceDefaultMethod;
			clone.OverriddenInterfaceMethod = OverriddenInterfaceMethod;
			clone.IsReturnEnumified = IsReturnEnumified;
			clone.IsStatic = IsStatic;
			clone.IsVirtual = IsVirtual;
			clone.JavaName = JavaName;
			clone.ApiJniSignature = ApiJniSignature;
			clone.JniSignatureOverride = JniSignatureOverride;
			clone.ManagedOverride = ManagedOverride;
			clone.ManagedReturn = ManagedReturn;
			clone.KotlinInlineClassReturnJniType = KotlinInlineClassReturnJniType;
			clone.KotlinInlineClassReturnNullable = KotlinInlineClassReturnNullable;
			clone.KotlinSuspendReturnType = KotlinSuspendReturnType;
			clone.KotlinFlowElementType = KotlinFlowElementType;
			clone.KotlinChannelElementType = KotlinChannelElementType;
			clone.KotlinReturnTypeArguments = KotlinReturnTypeArguments;
			clone.KotlinReturnTypeNullable = KotlinReturnTypeNullable;
			clone.IsKotlinExtension = IsKotlinExtension;
			clone.KotlinExtensionReceiverType = KotlinExtensionReceiverType;
			clone.KotlinExtensionProperty = KotlinExtensionProperty;
			clone.KotlinExtensionPropertyId = KotlinExtensionPropertyId;
			clone.KotlinOperator = KotlinOperator;
			clone.PropertyNameOverride = PropertyNameOverride;
			clone.IsRecordAccessor = IsRecordAccessor;
			clone.Return = Return;
			clone.ReturnNotNull = ReturnNotNull;
			clone.RetVal = RetVal.Clone (clone);
			clone.SourceApiLevel = SourceApiLevel;
			clone.ExplicitInterface = ExplicitInterface;

			return clone;
		}

		public string ConnectorName => $"Get{Name}{IDSignature}Handler";

		public string EscapedCallbackName => IdentifierValidator.CreateValidIdentifier ($"cb_{JavaName}_{Name}{IDSignatureWithReturnType}", true);

		public string EscapedIdName => IdentifierValidator.CreateValidIdentifier ($"id_{JavaName}{IDSignature}", true);

		internal void FillReturnType ()
		{
			RetVal = new ReturnValue (this, Return, ManagedReturn, IsReturnEnumified, ReturnNotNull);
		}

		internal string GetAdapterName (CodeGenerationOptions opt, string adapter)
		{
			if (string.IsNullOrEmpty (adapter))
				return adapter;
			if (AssemblyName == null)
				return adapter + ", " + opt.AssemblyName;
			return adapter + AssemblyName;
		}

		// Connectors for DIM are defined on the interface, not the implementing type
		public string GetConnectorNameFull (CodeGenerationOptions opt) => ConnectorName + (opt.SupportDefaultInterfaceMethods && IsInterfaceDefaultMethod ? $":{DeclaringType.AssemblyQualifiedName}, " + (AssemblyName ?? opt.AssemblyName) : string.Empty);

		internal string GetDelegateType (CodeGenerationOptions opt) => opt.GetJniMarshalDelegate (this);

		public string GetMetadataXPathReference (GenBase declaringType) =>
			$"{declaringType.MetadataXPathReference}/method[@name='{JavaName}'{Parameters.GetMethodXPathPredicate ()}]";

		public string GetSignature () => $"n_{JavaName}:{JniSignature}:{ConnectorName}";

		public string GetSkipInvokerSignature () => $"{DeclaringType.RawJniName}.{JavaName}{JniSignature}";

		public bool IsEventHandlerWithHandledProperty => RetVal.JavaName == "boolean" && EventName != "";

		public override bool IsGeneric => base.IsGeneric || RetVal.IsGeneric;

		public bool IsListenerConnector => (CanAdd || CanSet) && Parameters [0].IsListener;

		public bool IsOverride {
			get => !IsStatic && is_override;
			set => is_override = value;
		}

		public bool IsPropertyAccessor => CanGet || CanSet;

		public bool IsReturnCharSequence => RetVal.FullName.StartsWith ("Java.Lang.ICharSequence", StringComparison.Ordinal);

		public bool IsSimpleEventHandler => RetVal.IsVoid && (Parameters.Count == 0 || (Parameters.HasSender && Parameters.Count == 1));

		public bool IsVoid => RetVal.JavaName == "void";

		public string JniSignature => string.IsNullOrEmpty (JniSignatureOverride) ? "(" + Parameters.JniSignature + ")" + RetVal.JniName : JniSignatureOverride;

		public InterfaceGen ListenerType => Parameters [0].ListenerType;

		public override bool Matches (MethodBase other)
		{
			var ret = base.Matches (other);

			if (!ret)
				return ret;

			if (!(other is Method otherMethod))
				return false;

			if (RetVal.RawJavaType != otherMethod.RetVal.RawJavaType)
				return false;

			return true;
		}

		public string PropertyName {
			get {
				if (!IsPropertyAccessor)
					throw new InvalidOperationException ("Not a property: " + Name);
				var pn = PropertyNameOverride;
				if (pn != null)
					return pn;
				if (IsRecordAccessor && !HasGetPrefix)
					return Name;
				var nameBase = Name;
				if (CanAdd || CanSet || Name.StartsWith ("Get", StringComparison.Ordinal))
					nameBase = Name.Substring (3);
				if (IsAbstract && (CanGet && RetVal.IsGeneric || CanSet && Parameters [0].IsGeneric) &&
				    DeclaringType is ClassGen) // Interface methods cannot be RawXxx (because they are not generic so far...)
					return "Raw" + nameBase;
				return nameBase;
			}
		}

		public string ReturnType => RetVal.FullName;

		protected override bool OnValidate (CodeGenerationOptions opt, GenericParameterDefinitionList type_params, CodeGeneratorContext context)
		{
			if (GenericArguments != null)
				GenericArguments.Validate (opt, type_params, context);
			var tpl = GenericParameterDefinitionList.Merge (type_params, GenericArguments);
			if (!RetVal.Validate (opt, tpl, context))
				return false;

			if (!base.OnValidate (opt, tpl, context))
				return false;

			if (string.IsNullOrEmpty (JniSignatureOverride))
				return true;

			if (!JniSignatureUtilities.TryParseMethodSignature (JniSignatureOverride, out var parameters, out var returnType) || parameters.Length != Parameters.Count) {
				Report.LogCodedWarning (0, Report.WarningInvalidJniSignatureOverride, this, JniSignatureOverride, context.GetContextTypeMember ());
				return false;
			}
			for (int i = 0; i < parameters.Length; i++) {
				if (!JniSignatureUtilities.AreAbiCompatible (Parameters [i].Symbol.JniName, parameters [i])) {
					Report.LogCodedWarning (0, Report.WarningInvalidParameterType, Parameters [i], parameters [i], context.GetContextTypeMember ());
					return false;
				}
			}
			if (!JniSignatureUtilities.AreAbiCompatible (RetVal.Symbol.JniName, returnType)) {
				Report.LogCodedWarning (0, Report.WarningInvalidReturnType, this, returnType, context.GetContextTypeMember ());
				return false;
			}

			return true;
		}
	}
}
