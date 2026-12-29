package net.dot.android.tools.kotlin;

import com.google.gson.JsonElement;
import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Set;
import java.util.stream.Collectors;
import java.util.zip.ZipEntry;
import java.util.zip.ZipOutputStream;
import org.junit.Rule;
import org.junit.Test;
import org.junit.rules.TemporaryFolder;
import org.objectweb.asm.AnnotationVisitor;
import org.objectweb.asm.ClassReader;
import org.objectweb.asm.ClassVisitor;
import org.objectweb.asm.ClassWriter;
import org.objectweb.asm.Opcodes;

import static org.junit.Assert.*;

public class MetadataExtractorTest {
    @Rule public TemporaryFolder temp = new TemporaryFolder();

    @Test
    public void preservesExactDeclarationsAndDoesNotLeaveStaleOutput() throws Exception {
        Path root = temp.getRoot().toPath();
        Path fixtures = Path.of(System.getProperty("fixtureDirectory"));
        Path classes = fixtures.resolve("kotlin-gradle").resolve("build").resolve("classes");
        Path unsigned = fixtures.resolve("kotlin-ThirdParty").resolve("UByteArray.class");
        Path modern = root.resolve("modern.jar");
        try (var jar = new ZipOutputStream(Files.newOutputStream(modern)); var files = Files.walk(classes)) {
            for (Path file : files.filter(p -> p.toString().endsWith(".class")).toList()) {
                addClass(jar, Files.readAllBytes(file));
            }
        }
        Path legacy = root.resolve("legacy.jar");
        try (var jar = new ZipOutputStream(Files.newOutputStream(legacy))) {
            addClass(jar, Files.readAllBytes(unsigned));
        }
        Path output = root.resolve("descriptor.json");
        var result = run(output, modern, legacy);
        assertEquals(result.message(), 0, result.exitCode());
        byte[] first = Files.readAllBytes(output);
        result = run(output, legacy, modern, modern);
        assertEquals(result.message(), 0, result.exitCode());
        assertArrayEquals(first, Files.readAllBytes(output));

        JsonObject descriptor = JsonParser.parseString(new String(first, StandardCharsets.UTF_8)).getAsJsonObject();
        assertFalse(descriptor.get("asm").isJsonNull());
        var overloads = metadata(descriptor, "xat/bytecode/tests/AmbiguousOverloads");
        assertEquals(Set.of("(I)V", "(Ljava/lang/String;)V"), members(overloads, "functions", "put").stream()
                .map(f -> signature(f, "signature").get("descriptor").getAsString()).collect(Collectors.toSet()));
        assertEquals("renamed", signature(member(overloads, "functions", "original"), "signature").get("name").getAsString());

        var unsignedArray = metadata(descriptor, "kotlin/UByteArray");
        assertEquals("([BB)Z", signature(member(unsignedArray, "functions", "contains"), "signature")
                .get("descriptor").getAsString());
        var length = metadata(descriptor, "xat/bytecode/tests/MemberLength");
        var lengthClass = length.getAsJsonObject("klass");
        assertTrue(lengthClass.get("valueClass").getAsBoolean());
        assertEquals("kotlin/Double", lengthClass.getAsJsonObject("underlyingValueType").get("name").getAsString());
        var checked = member(length, "properties", "checked");
        assertEquals("(D)D", signature(checked, "getter").get("descriptor").getAsString());
        assertEquals("(DD)V", signature(checked, "setter").get("descriptor").getAsString());
        var references = metadata(descriptor, "xat/bytecode/tests/ReferenceValues");
        var nullableNames = member(references, "properties", "nullableNames").getAsJsonObject("returnType");
        assertEquals("xat/bytecode/tests/Names", nullableNames.get("name").getAsString());
        assertTrue(nullableNames.get("nullable").getAsBoolean());

        Path unsupported = root.resolve("unsupported.jar");
        var writer = new ClassWriter(0);
        new ClassReader(Files.readAllBytes(unsigned)).accept(new ClassVisitor(Opcodes.ASM9, writer) {
            @Override
            public AnnotationVisitor visitAnnotation(String descriptor, boolean visible) {
                var next = super.visitAnnotation(descriptor, visible);
                if (!descriptor.equals("Lkotlin/Metadata;")) {
                    return next;
                }
                return new AnnotationVisitor(Opcodes.ASM9, next) {
                    @Override
                    public void visit(String name, Object value) {
                        super.visit(name, name.equals("mv") ? new int[] {99, 0, 0} : value);
                    }
                };
            }
        }, 0);
        try (var jar = new ZipOutputStream(Files.newOutputStream(unsupported))) {
            addClass(jar, writer.toByteArray());
        }
        result = run(output, unsupported);
        assertNotEquals(0, result.exitCode());
        assertTrue(result.message(), result.message().contains("unsupported.jar!kotlin/UByteArray.class")
                && result.message().contains("99.0.0"));
        assertFalse(Files.exists(output));

        Files.write(output, first);
        Path notJar = Files.writeString(root.resolve("unsupported.aar"), "not a JAR");
        result = run(output, notJar);
        assertNotEquals(0, result.exitCode());
        assertTrue(result.message(), result.message().contains("Expected a JAR archive"));
        assertArrayEquals(first, Files.readAllBytes(output));

        Path malformed = Files.writeString(root.resolve("malformed.jar"), "not a ZIP file");
        result = run(output, malformed);
        assertNotEquals(0, result.exitCode());
        assertTrue(result.message(), result.message().contains("Invalid archive"));
        assertFalse(Files.exists(output));
    }

    private static void addClass(ZipOutputStream jar, byte[] bytes) throws IOException {
        jar.putNextEntry(new ZipEntry(new ClassReader(bytes).getClassName() + ".class"));
        jar.write(bytes);
        jar.closeEntry();
    }

    private static JsonObject metadata(JsonObject descriptor, String owner) {
        for (JsonElement element : descriptor.getAsJsonArray("classes")) {
            var klass = element.getAsJsonObject();
            if (owner.equals(klass.get("binaryName").getAsString())) {
                return klass.getAsJsonObject("kotlin");
            }
        }
        throw new AssertionError("Missing class " + owner);
    }

    private static ArrayList<JsonObject> members(JsonObject metadata, String kind, String name) {
        var matches = new ArrayList<JsonObject>();
        for (JsonElement element : metadata.getAsJsonObject("declarations").getAsJsonArray(kind)) {
            var member = element.getAsJsonObject();
            if (name.equals(member.get("name").getAsString())) {
                matches.add(member);
            }
        }
        return matches;
    }

    private static JsonObject member(JsonObject metadata, String kind, String name) {
        var matches = members(metadata, kind, name);
        assertEquals(name, 1, matches.size());
        return matches.get(0);
    }

    private static JsonObject signature(JsonObject member, String kind) {
        var signature = member.getAsJsonObject(kind);
        assertTrue(signature.toString(), signature.get("present").getAsBoolean());
        return signature;
    }

    private record Result(int exitCode, String message) {}

    private static Result run(Path output, Path... inputs) throws Exception {
        Path launcher = Path.of(System.getProperty("java.home"), "bin", "java");
        var args = new ArrayList<>(java.util.List.of(launcher.toString(), "-jar",
                System.getProperty("extractorJar"), "--output", output.toString()));
        for (Path path : inputs) {
            args.add("--archive");
            args.add(path.toString());
        }
        var process = new ProcessBuilder(args).redirectErrorStream(true).start();
        String message = new String(process.getInputStream().readAllBytes(), StandardCharsets.UTF_8);
        return new Result(process.waitFor(), message);
    }
}
