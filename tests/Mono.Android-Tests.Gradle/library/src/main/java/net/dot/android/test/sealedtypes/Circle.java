package net.dot.android.test.sealedtypes;

public final class Circle extends Shape {

	private final double radius;

	public Circle (double radius) {
		this.radius = radius;
	}

	public double getRadius () {
		return radius;
	}

	@Override
	public double area () {
		return Math.PI * radius * radius;
	}
}
