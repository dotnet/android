package net.dot.android.test;

import java.util.Optional;
import java.util.OptionalInt;
import java.util.OptionalLong;
import java.util.OptionalDouble;

public final class OptionalValues {
    public Optional<String> name(boolean present) {
        return present ? Optional.of("name") : Optional.empty();
    }

    public Optional<OptionalValues> peer(boolean present) {
        return present ? Optional.of(this) : Optional.empty();
    }

    public OptionalInt count(boolean present) {
        return present ? OptionalInt.of(42) : OptionalInt.empty();
    }

    public OptionalLong distance(boolean present) {
        return present ? OptionalLong.of(12345678900L) : OptionalLong.empty();
    }

    public OptionalDouble ratio(boolean present) {
        return present ? OptionalDouble.of(0.5) : OptionalDouble.empty();
    }
}
