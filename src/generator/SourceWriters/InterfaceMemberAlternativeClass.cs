using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Java.Interop.Tools.Generator;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	public class InterfaceMemberAlternativeClass : ClassWriter
	{
		readonly List<TypeWriter> sibling_classes = new List<TypeWriter> ();

		internal static bool ShouldGenerate (InterfaceGen iface) =>
			!iface.NoAlternatives && (iface.Fields.Count > 0 || iface.Methods.Any (m => m.IsStatic));

		// Historically .NET has not allowed interface implemented fields or constants, so we
		// initially worked around that by moving them to an abstract class, generally
		// IMyInterface -> MyInterfaceConsts
		// This was later expanded to accomodate static interface methods, creating a more appropriately named class
		// IMyInterface -> MyInterface
		// In this case the XXXConsts class is [Obsolete]'d and simply inherits from the newer class
		// in order to maintain backward compatibility.
		// If we're creating a binding that supports DIM, we remove the XXXConsts class as they've been
		// [Obsolete:iserror] for a long time, and we add [Obsolete] to the interface "class".
		public InterfaceMemberAlternativeClass (InterfaceGen iface, CodeGenerationOptions opt, CodeGeneratorContext context)
		{
			var should_obsolete = opt.SupportInterfaceConstants && opt.SupportDefaultInterfaceMethods;

			Name = iface.HasManagedName
				? iface.Name.Substring (1) + "Consts"
				: iface.Name.Substring (1);

			Inherits = "Java.Lang.Object";

			IsPublic = true;
			IsAbstract = true;

			UsePriorityOrder = true;

			SourceWriterExtensions.AddSupportedOSPlatform (Attributes, iface, opt);
			SourceWriterExtensions.AddExperimental (Attributes, iface);

			// Place this class in a dummy package that won't conflict the actual interface
			Attributes.Add (new RegisterAttr ("mono/internal/" + iface.RawJniName, noAcw: true, additionalProperties: iface.AdditionalAttributeString ()) { AcwLast = true });

			if (should_obsolete)
				SourceWriterExtensions.AddObsolete (Attributes, $"Use the '{iface.FullName}' type. This class will be removed in a future release.", opt);

			Constructors.Add (new ConstructorWriter { Name = Name, IsInternal = true });

			var needs_peer_members = AddFields (iface, should_obsolete, opt, context);
			AddMethods (iface, should_obsolete, opt);

			if (needs_peer_members || iface.Methods.Where (m => m.IsStatic).Any ())
				Fields.Add (new PeerMembersField (opt, iface.RawJniName, Name, false));

			if (!iface.HasManagedName && !opt.SupportInterfaceConstants)
				sibling_classes.Add (new InterfaceConstsForwardClass (iface, opt));
		}

		void AddMethods (InterfaceGen iface, bool shouldObsolete, CodeGenerationOptions opt)
		{
			var callTarget = GetAlternativeTypeName (iface, opt);

			foreach (var method in iface.Methods.Where (m => m.IsStatic)) {
				var original = method.Deprecated;

				if (shouldObsolete && string.IsNullOrWhiteSpace (method.Deprecated))
					method.Deprecated = $"Use '{iface.FullName}.{method.AdjustedName}'. This class will be removed in a future release.";

				Methods.Add (new BoundMethod (iface, method, opt, true, isShadow: GenBase.RequiresNewForJavaObjectMethod (method.AdjustedName, method, opt)));

				if (iface.MethodEmitsStringOverload (method))
					Methods.Add (new BoundMethodStringOverload (method, opt, iface, isShadow: GenBase.RequiresNewForJavaObjectMethod (method.Name, method, opt, stringOverload: true)));

				if (method.Asyncify)
					Methods.Add (new MethodAsyncWrapper (method, opt, iface, isShadow: GenBase.RequiresNewForJavaObjectMethod (method.AdjustedName + "Async", method, opt)));
				if (JavaOptionalMethodWrapper.ShouldGenerate (method, iface, opt, Name) &&
						// Fields copied from parent interfaces can use the same name.
						!Fields.Any (f => f.Name == method.AdjustedName + "OrNull") &&
						!Properties.Any (p => p.Name == method.AdjustedName + "OrNull"))
					Methods.Add (new JavaOptionalMethodWrapper (method, iface, opt, isShadow: GenBase.RequiresNewForJavaObjectMethod (method.AdjustedName + "OrNull", method, opt), callTarget: callTarget));

				method.Deprecated = original;
			}
		}

		bool AddFields (InterfaceGen iface, bool shouldObsolete, CodeGenerationOptions opt, CodeGeneratorContext context)
		{
			var seen = new Dictionary<string, GenBase> ();

			var original_fields = DeprecateFields (iface, shouldObsolete);
			var needs_peer_members = AddInterfaceFields (iface, iface, iface.Fields, seen, opt, context);
			RestoreDeprecatedFields (original_fields);

			foreach (var i in iface.GetAllImplementedInterfaces ().OfType<InterfaceGen> ()) {
				AddInlineComment ($"// The following are fields from: {i.JavaName}");

				original_fields = DeprecateFields (i, shouldObsolete);
				var useDeclaringType = i.RawVisibility == "public" && (!i.IsConstSugar (opt) || !i.NoAlternatives);
				var membersField = useDeclaringType ? $"_members_{i.JavaFullNameId}" : "_members";
				if (AddInterfaceFields (iface, i, i.Fields, seen, opt, context, membersField)) {
					if (useDeclaringType) {
						var managedPeerType = i.IsConstSugar (opt)
							? GetAlternativeTypeName (i, opt)
							: opt.GetOutputName (i.FullName);
						Fields.Add (new PeerMembersField (opt, i.RawJniName, managedPeerType, true, membersField));
					} else {
						needs_peer_members = true;
					}
				}
				RestoreDeprecatedFields (original_fields);
			}

			return needs_peer_members;
		}

		bool AddInterfaceFields (InterfaceGen enclosingIface, InterfaceGen iface, List<Field> fields, Dictionary<string, GenBase> seen, CodeGenerationOptions opt, CodeGeneratorContext context, string membersField = "_members")
		{
			var needs_property = false;

			foreach (var f in fields) {
				if (iface.ContainsName (f.Name)) {
					Report.LogCodedWarning (0, SourceWriterExtensions.GetFieldCollisionMessage (iface, f), f, iface.FullName, f.Name, iface.JavaName);
					continue;
				}

				if (seen.TryGetValue (f.Name, out var existingOwner)) {
					if (!SourceWriterExtensions.IsShadowedInterfaceField (existingOwner, iface) && !enclosingIface.IsWarningSuppressed ("BG8402"))
						Report.LogCodedWarning (0, Report.WarningDuplicateField, f, iface.FullName, f.Name, iface.JavaName);
					continue;
				}

				if (f.Validate (opt, iface.TypeParameters, context)) {
					seen [f.Name] = iface;
					needs_property = needs_property || f.NeedsProperty;

					var isShadow = GenBase.RequiresNewForJavaObject (f.Name, null, opt);
					if (f.NeedsProperty)
						Properties.Add (new BoundFieldAsProperty (iface, f, opt, isShadow, membersField));
					else
						Fields.Add (new BoundField (iface, f, opt, isShadow));
				}
			}

			return needs_property;
		}

		static string GetAlternativeTypeName (InterfaceGen iface, CodeGenerationOptions opt)
		{
			var name = iface.HasManagedName ? iface.Name.Substring (1) + "Consts" : iface.Name.Substring (1);
			var fullName = iface.FullName.Substring (0, iface.FullName.Length - iface.Name.Length) + name;
			return opt.GetOutputName (fullName);
		}

		List<(Field field, bool deprecated, string comment)> DeprecateFields (InterfaceGen iface, bool shouldObsolete)
		{
			var original_fields = iface.Fields.Select (f => (f, f.IsDeprecated, f.DeprecatedComment)).ToList ();

			if (!shouldObsolete)
				return original_fields;

			foreach (var f in iface.Fields) {
				// Only use this derprecation if it's not already deprecated for another reason
				if (!f.IsDeprecated) {
					f.IsDeprecated = true;
					f.DeprecatedComment = $"Use '{iface.FullName}.{f.Name}'. This class will be removed in a future release."; ;
				}
			}

			return original_fields;
		}

		void RestoreDeprecatedFields (List<(Field field, bool deprecated, string comment)> fields)
		{
			foreach (var (field, deprecated, comment) in fields) {
				field.IsDeprecated = deprecated;
				field.DeprecatedComment = comment;
			}
		}

		public override void Write (CodeWriter writer)
		{
			base.Write (writer);

			WriteSiblingClasses (writer);
		}

		public void WriteSiblingClasses (CodeWriter writer)
		{
			foreach (var sibling in sibling_classes) {
				writer.WriteLine ();
				sibling.Write (writer);
			}
		}
	}

	public class InterfaceConstsForwardClass : ClassWriter
	{
		public InterfaceConstsForwardClass (InterfaceGen iface, CodeGenerationOptions opt)
		{
			Name = iface.Name.Substring (1) + "Consts";
			Inherits = iface.Name.Substring (1);

			IsPublic = true;
			IsAbstract = true;

			// Place this class in a dummy package that won't conflict the actual interface
			Attributes.Add (new RegisterAttr ("mono/internal/" + iface.RawJniName, noAcw: true, additionalProperties: iface.AdditionalAttributeString ()));

			SourceWriterExtensions.AddObsolete (Attributes, $"Use the '{iface.Name.Substring (1)}' type. This type will be removed in a future release.", opt, isError: true);

			Constructors.Add (new ConstructorWriter {
				Name = Name,
				IsPrivate = true
			});
		}
	}
}
