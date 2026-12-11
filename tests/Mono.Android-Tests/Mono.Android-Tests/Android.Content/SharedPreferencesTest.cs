using System;
using Android.App;
using Android.Content;
using NUnit.Framework;

namespace Android.ContentTests;

[TestFixture]
public class SharedPreferencesTest
{
    const string Name = "testpreferences";
    const int Count = 1000;

    ISharedPreferences GetPreferences () =>
        Application.Context.GetSharedPreferences (Name, FileCreationMode.Private);

    [Test]
    public void PutAndGetManyValues ()
    {
        // Each overlapping Apply snapshots the map; batch the values to avoid retaining growing copies.
        using (var prefs = GetPreferences ()) {
            using var editor = prefs.Edit ();
            for (int i = 0; i < Count; i++) {
                editor.PutString ("key" + i, "value" + i);
            }
            editor.Apply ();
        }

        for (int i = 0; i < Count; i++) {
            using var prefs = GetPreferences ();
            Assert.AreEqual ("value" + i, prefs.GetString ("key" + i, null));
        }
    }
}
