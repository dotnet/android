package net.dot.android.test.sealedtypes;

public final class Square extends Shape {

	private final double side;

	public Square (double side) {
		this.side = side;
	}

	public double getSide () {
		return side;
	}

	@Override
	public double area () {
		return side * side;
	}
}
