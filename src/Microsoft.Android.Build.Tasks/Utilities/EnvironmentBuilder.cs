using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Build.Framework;

namespace Xamarin.Android.Tasks;

class EnvironmentBuilder
{
	readonly Dictionary<string, string> environmentVariables;
	readonly Dictionary<string, string> systemProperties;

	public IDictionary<string, string> EnvironmentVariables => environmentVariables;
	public IDictionary<string, string> SystemProperties => systemProperties;

	public EnvironmentBuilder ()
	{
		environmentVariables = new Dictionary<string, string> (StringComparer.Ordinal);
		systemProperties = new Dictionary<string, string> (StringComparer.Ordinal);
	}

	public void Read (ITaskItem[]? envItems, TaskEnvironment? taskEnvironment = null)
	{
		taskEnvironment ??= TaskEnvironment.Fallback;
		foreach (ITaskItem env in envItems ?? []) {
			foreach (string line in File.ReadLines (taskEnvironment.GetAbsolutePath (env.ItemSpec))) {
				AddEnvironmentVariableLine (line);
			}
		}
	}

	public void AddEnvironmentVariable (string name, string value)
	{
		if (name.Length == 0) {
			throw new ArgumentException ("Environment variable name must not be empty", nameof (name));
		}
		if (name.IndexOf ('\0') >= 0 || value.IndexOf ('\0') >= 0) {
			throw new ArgumentException ("Environment variables and system properties must not contain NUL characters");
		}

		if (Char.IsUpper(name [0]) || !Char.IsLetter(name [0])) {
			SetEnvironmentVariable (environmentVariables, name, value);
		} else {
			systemProperties [name] = value;
		}
	}

	public static void SetEnvironmentVariable (IDictionary<string, string> variables, string name, string value)
	{
		if (name == "DOTNET_STARTUP_HOOKS") {
			string startupHooks = variables.TryGetValue (name, out string? existing)
				? $"{existing}:{value}"
				: value;
			var hooks = new List<string> ();
			foreach (string hook in startupHooks.Split (':', StringSplitOptions.RemoveEmptyEntries)) {
				if (!hooks.Contains (hook)) {
					hooks.Add (hook);
				}
			}
			value = String.Join (":", hooks);
		}
		variables [name] = value;
	}

	public void AddEnvironmentVariableLine (string l)
	{
		string line = l.Trim ();
		if (line.IsNullOrEmpty () || line [0] == '#') {
			return;
		}

		string[] nv = line.Split (new char[]{'='}, 2);
		AddEnvironmentVariable (nv[0].Trim (), nv.Length < 2 ? "" : nv[1].Trim ());
	}
}
