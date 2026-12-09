package androidx.annotation;

import java.lang.annotation.ElementType;
import java.lang.annotation.Retention;
import java.lang.annotation.RetentionPolicy;
import java.lang.annotation.Target;

// Stub of `androidx.annotation.RequiresOptIn` from `androidx.annotation:annotation-experimental`.
@Retention (RetentionPolicy.CLASS)
@Target (ElementType.ANNOTATION_TYPE)
public @interface RequiresOptIn {
	Level level () default Level.ERROR;

	enum Level { WARNING, ERROR }
}
