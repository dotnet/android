package com.xamarin;

// Still a functional interface: `equals`, default, and static methods do not count.
public interface ObjectMethodsSam {
	int compare (Object a, Object b);
	boolean equals (Object obj);
	default int reversed (Object a, Object b) { return compare (b, a); }
	static ObjectMethodsSam natural () { return (a, b) -> 0; }
}
