using System;
using System.Diagnostics.CodeAnalysis;
using Java.Interop;

namespace Android.Views {

	partial class Window {

		/// <summary>
		/// Finds a view in this window's view hierarchy by its resource identifier.
		/// </summary>
		/// <typeparam name="T">The type of view to return.</typeparam>
		/// <param name="id">The resource identifier of the view to find.</param>
		/// <returns>The matching view as <typeparamref name="T"/>, or <see langword="null"/> if no matching view is found.</returns>
		/// <exception cref="InvalidCastException">The matching view cannot be cast to <typeparamref name="T"/>.</exception>
		/// <seealso href="https://developer.android.com/reference/android/view/Window#findViewById(int)">Android documentation for <c>android.view.Window.findViewById</c></seealso>
		public T? FindViewById<
				[DynamicallyAccessedMembers (Constructors)]
				T
		> (int id)
			where T : Android.Views.View
		{
			return this.FindViewById (id).JavaCast<T> ();
		}
	}
}
