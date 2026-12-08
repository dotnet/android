package com.xamarin;

public abstract sealed class SealedShape permits SealedShape.Circle, SealedShape.Square {

	public static final class Circle extends SealedShape {
	}

	public static final class Square extends SealedShape {
	}
}
