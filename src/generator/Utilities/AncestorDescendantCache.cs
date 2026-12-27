using System;
using System.Collections.Generic;
using System.Linq;

namespace MonoDroid.Generation.Utilities
{
	// Finding all descendants of a type is expensive, so we cache the results here
	public class AncestorDescendantCache
	{
		readonly List<GenBase> gens;
		readonly Dictionary<GenBase, IEnumerable<GenBase>> cache = new Dictionary<GenBase, IEnumerable<GenBase>> ();
		Dictionary<GenBase, List<GenBase>> children;

		public AncestorDescendantCache (List<GenBase> gens)
		{
			this.gens = gens;
		}

		public IEnumerable<GenBase> GetAncestorsAndDescendants (GenBase gen)
		{
			if (cache.TryGetValue (gen, out var value))
				return value;

			var new_value = GetAncestors (gen).Concat (GetDescendants (gen)).ToList ();

			cache [gen] = new_value;

			return new_value;
		}

		IEnumerable<GenBase> GetAncestors (GenBase gen)
		{
			for (var g = gen.BaseGen; g != null; g = g.BaseGen)
				yield return g;
		}

		IEnumerable<GenBase> GetDescendants (GenBase gen)
		{
			if (children == null) {
				children = new Dictionary<GenBase, List<GenBase>> ();
				foreach (var g in gens) {
					if (g.BaseGen is not GenBase baseGen)
						continue;
					if (!children.TryGetValue (baseGen, out var list))
						children.Add (baseGen, list = new List<GenBase> ());
					list.Add (g);
				}
			}

			if (!children.TryGetValue (gen, out var directDescendants))
				yield break;

			foreach (var directDescendant in directDescendants) {
				yield return directDescendant;

				foreach (var indirectDescendant in GetDescendants (directDescendant))
					yield return indirectDescendant;
			}
		}
	}
}
