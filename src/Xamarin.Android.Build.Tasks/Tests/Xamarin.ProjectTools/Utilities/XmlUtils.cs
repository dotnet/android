using System.Globalization;
using System.Linq;
using System.Text;

namespace Xamarin.ProjectTools
{
	static class XmlUtils
	{
		public static string ToXml (IShortFormProject project)
		{
			var sb = new StringBuilder ();
			foreach (var pg in project.PropertyGroups) {
				if (pg.Properties.Count == 0)
					continue;
				if (string.IsNullOrEmpty (pg.Condition)) {
					sb.AppendLine ("\t<PropertyGroup>");
				} else {
					sb.AppendLine (CultureInfo.InvariantCulture, $"\t<PropertyGroup Condition=\"{pg.Condition}\">");
				}
				foreach (var p in pg.Properties) {
					var conditon = string.IsNullOrEmpty (p.Condition) ? "" : $" Condition=\"{p.Condition}\"";
					sb.AppendLine (CultureInfo.InvariantCulture, $"\t\t<{p.Name}{conditon}>{p.Value ()}</{p.Name}>");
				}
				sb.AppendLine ("\t</PropertyGroup>");
			}
			if (project.PackageReferences.Count > 0) {
				sb.AppendLine ("\t<ItemGroup>");
				foreach (var pr in project.PackageReferences) {
					var condition = string.IsNullOrEmpty (pr.Condition) ? "" : $" Condition=\"{pr.Condition}\"";
					sb.AppendLine (CultureInfo.InvariantCulture, $"\t\t<PackageReference Include=\"{pr.Id}\" Version=\"{pr.Version}\"{condition}/>");
				}
				sb.AppendLine ("\t</ItemGroup>");
			}
			if (project.EnableDefaultItems) {
				// If $(EnableDefaultItems), then only OtherBuildItems (excluding EmbeddedResource) and References are added
				if (project.References.Count > 0) {
					sb.AppendLine ("\t<ItemGroup>");
					foreach (var reference in project.References) {
						AppendBuildItem (sb, reference);
					}
					sb.AppendLine ("\t</ItemGroup>");
				}
				if (project.OtherBuildItems.Count > 0) {
					sb.AppendLine ("\t<ItemGroup>");
					foreach (var bi in project.OtherBuildItems) {
						// If its an EmbeddedResource ignore it, unless it has an Update method set.
						if (bi.BuildAction != BuildActions.EmbeddedResource || bi.Update != null) {
							AppendBuildItem (sb, bi);
						}
					}
					sb.AppendLine ("\t</ItemGroup>");
				}
			} else if (project.ItemGroupList.Count > 0) {
				foreach (var itemGroup in project.ItemGroupList) {
					if (itemGroup.Count == 0)
						continue;
					sb.AppendLine ("\t<ItemGroup>");
					foreach (var bi in itemGroup) {
						AppendBuildItem (sb, bi);
					}
					sb.AppendLine ("\t</ItemGroup>");
				}
			}
			foreach (var import in project.Imports) {
				var projectName = import.Project ();
				if (projectName != "Directory.Build.props" && projectName != "Directory.Build.targets")
					sb.AppendLine (CultureInfo.InvariantCulture, $"\t<Import Project=\"{projectName}\" />");
			}
			return $"<Project Sdk=\"{project.Sdk}\">\r\n{sb}\r\n</Project>";
		}

		static void AppendBuildItem (StringBuilder sb, BuildItem bi)
		{
			if (bi.Deleted)
				return;
			sb.Append (CultureInfo.InvariantCulture, $"\t\t<{bi.BuildAction} ");
			if (bi.Include != null) sb.Append (CultureInfo.InvariantCulture, $"Include=\"{bi.Include ()}\" ");
			if (bi.Update != null) sb.Append (CultureInfo.InvariantCulture, $"Update=\"{bi.Update ()}\" ");
			if (bi.Remove != null) sb.Append (CultureInfo.InvariantCulture, $"Remove=\"{bi.Remove ()}\" ");
			if (bi.Generator != null) sb.Append (CultureInfo.InvariantCulture, $"Generator=\"{bi.Generator ()}\" ");
			if (bi.DependentUpon != null) sb.Append (CultureInfo.InvariantCulture, $"DependentUpon=\"{bi.DependentUpon ()}\" ");
			if (bi.Version != null) sb.Append (CultureInfo.InvariantCulture, $"Version=\"{bi.Version ()}\" ");
			if (bi.SubType != null) sb.Append (CultureInfo.InvariantCulture, $"SubType=\"{bi.SubType ()}\" ");
			if (!bi.Metadata.Any ()) {
				sb.AppendLine ($"\t\t/>");
			} else {
				sb.AppendLine ($">");
				foreach (var kvp in bi.Metadata) {
					sb.AppendLine (CultureInfo.InvariantCulture, $"\t\t\t<{kvp.Key}>{kvp.Value}</{kvp.Key}>");
				}
				sb.AppendLine (CultureInfo.InvariantCulture, $"\t\t</{bi.BuildAction}>");
			}
		}
	}
}
