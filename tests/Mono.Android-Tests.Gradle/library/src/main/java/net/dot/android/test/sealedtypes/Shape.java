package net.dot.android.test.sealedtypes;

// A Java 17 sealed class. The C# binding is `closed`, so C# code in other assemblies cannot subclass it.
public abstract sealed class Shape permits Circle, Square, Point {

	protected Shape () {
	}

	public abstract double area ();

	// Point is not public, so .NET sees it as the ShapeInvoker type.
	public static Shape point () {
		return new Point ();
	}

	public static String describe (Shape shape) {
		if (shape instanceof Circle)
			return "circle";
		if (shape instanceof Square)
			return "square";
		return "point";
	}
}

final class Point extends Shape {

	@Override
	public double area () {
		return 0;
	}
}
