using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using Mono.Cecil;

// Writes Mono.Android.dll, a compatibility facade that forwards every type of Microsoft.Android.dll
// that other assemblies can reference, so that assemblies compiled against Mono.Android keep working.

const string FacadeAssemblyName = "Mono.Android";

if (args.Length != 3) {
	Console.Error.WriteLine ("Usage: create-android-type-forwarder <bindings-assembly> <output-assembly> <strong-name-key>");
	return 1;
}

using var bindings = AssemblyDefinition.ReadAssembly (args [0]);
if (bindings.Name.Name == FacadeAssemblyName) {
	Console.Error.WriteLine ($"The bindings assembly must not be named '{FacadeAssemblyName}'.");
	return 1;
}

var facadeName = new AssemblyNameDefinition (FacadeAssemblyName, bindings.Name.Version) {
	Culture = bindings.Name.Culture,
	PublicKey = bindings.Name.PublicKey,
	HasPublicKey = bindings.Name.HasPublicKey,
};
using var facade = AssemblyDefinition.CreateAssembly (facadeName, FacadeAssemblyName, ModuleKind.Dll);
var targetAssembly = new AssemblyNameReference (bindings.Name.Name, bindings.Name.Version) {
	Culture = bindings.Name.Culture,
	PublicKeyToken = bindings.Name.PublicKeyToken,
};
facade.MainModule.AssemblyReferences.Add (targetAssembly);

// Let the trimmer remove unused forwarders, as it does for the bindings assembly.
foreach (var attribute in bindings.CustomAttributes) {
	if (attribute.AttributeType.FullName == "System.Reflection.AssemblyMetadataAttribute" &&
			attribute.ConstructorArguments.Count == 2 &&
			(string) attribute.ConstructorArguments [0].Value == "IsTrimmable") {
		var copy = new CustomAttribute (facade.MainModule.ImportReference (attribute.Constructor));
		foreach (var argument in attribute.ConstructorArguments) {
			copy.ConstructorArguments.Add (new CustomAttributeArgument (facade.MainModule.ImportReference (argument.Type), argument.Value));
		}
		facade.CustomAttributes.Add (copy);
	}
}

var expectedNames = new HashSet<string> (StringComparer.Ordinal);
foreach (var type in bindings.MainModule.Types) {
	if (type.IsPublic) {
		AddForwarder (type, targetAssembly, declaringType: null);
	}
}

// Types that the bindings assembly itself forwards elsewhere (e.g. to Java.Interop) were also
// reachable through Mono.Android, so forward them directly to their destination.
var forwardedScopes = new Dictionary<string, AssemblyNameReference> (StringComparer.Ordinal);
foreach (var exported in bindings.MainModule.ExportedTypes) {
	if (exported.DeclaringType is not null || !exported.IsForwarder || exported.Scope is not AssemblyNameReference scope) {
		continue;
	}
	if (!forwardedScopes.TryGetValue (scope.FullName, out var reference)) {
		reference = new AssemblyNameReference (scope.Name, scope.Version) {
			Culture = scope.Culture,
			PublicKeyToken = scope.PublicKeyToken,
		};
		facade.MainModule.AssemblyReferences.Add (reference);
		forwardedScopes.Add (scope.FullName, reference);
	}
	AddExportedTypes (exported, reference, declaringType: null);
}

if (expectedNames.Count == 0) {
	Console.Error.WriteLine ("The bindings assembly contains no public types to forward.");
	return 1;
}

facade.Write (args [1], new WriterParameters {
	DeterministicMvid = true,
	Timestamp = GetTimestamp (args [0]),
	StrongNameKeyBlob = File.ReadAllBytes (args [2]),
});

using var generatedFacade = AssemblyDefinition.ReadAssembly (args [1]);
var generatedTypes = generatedFacade.MainModule.ExportedTypes;
var generatedNames = new HashSet<string> (generatedTypes.Select (type => type.FullName), StringComparer.Ordinal);
if (generatedFacade.Name.Name != FacadeAssemblyName ||
		generatedFacade.Name.Version != bindings.Name.Version ||
		!generatedFacade.Name.HasPublicKey ||
		!generatedFacade.Name.PublicKey.SequenceEqual (bindings.Name.PublicKey) ||
		generatedFacade.MainModule.Types.Any (type => type.Name != "<Module>") ||
		generatedTypes.Any (type => type.DeclaringType is null && !type.IsForwarder) ||
		!generatedNames.SetEquals (expectedNames)) {
	Console.Error.WriteLine ($"The generated facade '{args [1]}' does not match the identity or public types of '{args [0]}'.");
	return 1;
}

Console.WriteLine ($"Wrote {expectedNames.Count} type forwarders to '{args [1]}'.");
return 0;

void AddForwarder (TypeDefinition type, AssemblyNameReference scope, ExportedType? declaringType)
{
	var exported = AddExportedType (type.Namespace, type.Name, scope, declaringType);
	foreach (var nested in type.NestedTypes) {
		// Like Roslyn's [TypeForwardedTo], include every nested type that other assemblies can see.
		if (nested.IsNestedPublic || nested.IsNestedFamily || nested.IsNestedFamilyOrAssembly) {
			AddForwarder (nested, scope, exported);
		}
	}
}

void AddExportedTypes (ExportedType bindingsType, AssemblyNameReference scope, ExportedType? declaringType)
{
	var exported = AddExportedType (bindingsType.Namespace, bindingsType.Name, scope, declaringType);
	foreach (var nested in bindings.MainModule.ExportedTypes) {
		if (nested.DeclaringType == bindingsType) {
			AddExportedTypes (nested, scope, exported);
		}
	}
}

ExportedType AddExportedType (string @namespace, string name, AssemblyNameReference scope, ExportedType? declaringType)
{
	var exported = declaringType is null
		? new ExportedType (@namespace, name, facade.MainModule, scope) {
			Attributes = Mono.Cecil.TypeAttributes.Forwarder,
		}
		: new ExportedType ("", name, facade.MainModule, scope) {
			DeclaringType = declaringType,
		};
	facade.MainModule.ExportedTypes.Add (exported);
	expectedNames.Add (exported.FullName);
	return exported;
}

// Reuse the bindings assembly's deterministic timestamp so the facade is reproducible.
static uint GetTimestamp (string path)
{
	using var reader = new PEReader (File.OpenRead (path));
	return (uint) reader.PEHeaders.CoffHeader.TimeDateStamp;
}
