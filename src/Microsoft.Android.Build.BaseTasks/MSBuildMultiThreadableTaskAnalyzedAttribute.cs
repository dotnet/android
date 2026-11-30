using System;

namespace Microsoft.Build.Framework
{
	// Microsoft.Build.TaskAuthoring.Analyzer finds this attribute by name and then checks the helper class.
	// Microsoft.Build.Framework does not ship it.
	[AttributeUsage (AttributeTargets.Class, Inherited = false)]
	internal sealed class MSBuildMultiThreadableTaskAnalyzedAttribute : Attribute
	{
	}
}
