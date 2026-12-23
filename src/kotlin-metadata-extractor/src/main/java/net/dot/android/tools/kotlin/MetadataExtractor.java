package net.dot.android.tools.kotlin;

import com.google.gson.Gson;
import com.google.gson.GsonBuilder;
import com.google.gson.JsonIOException;
import java.io.IOException;
import java.io.OutputStream;
import java.nio.file.Files;
import java.nio.file.LinkOption;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.security.DigestInputStream;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.HashMap;
import java.util.HexFormat;
import java.util.List;
import java.util.Locale;
import java.util.HashSet;
import java.util.Map;
import java.util.Set;
import java.util.zip.ZipFile;
import kotlin.metadata.jvm.JvmMetadataVersion;
import org.objectweb.asm.ClassReader;

public final class MetadataExtractor {
    private static final Gson JSON = new GsonBuilder().serializeNulls().disableHtmlEscaping().create();

    record Archive(String name, String sha256) {}
    record Origin(int archive, String entry, String sha256) {}
    record ClassFacts(String binaryName, Origin origin, KotlinFacts.Metadata kotlin) {}
    record Descriptor(int schemaVersion, String toolVersion, String kotlinMetadataReader, String asm, List<Archive> inputs,
                      List<ClassFacts> classes) {}

    public static void main(String[] args) {
        try {
            run(args);
        } catch (IOException | IllegalArgumentException | JsonIOException e) {
            System.err.println("kotlin-metadata-extractor: " + e.getMessage());
            System.exit(1);
        }
    }

    static void run(String... args) throws IOException {
        var inputs = new ArrayList<Path>();
        Path output = null;
        for (int i = 0; i < args.length; i += 2) {
            if (i + 1 == args.length) {
                throw new IllegalArgumentException("Missing value for " + args[i]);
            }
            Path path = Path.of(args[i + 1]).toAbsolutePath().normalize();
            switch (args[i]) {
                case "--archive" -> inputs.add(path);
                case "--output" -> {
                    if (output != null) {
                        throw new IllegalArgumentException("Specify --output only once.");
                    }
                    output = path;
                }
                default -> throw new IllegalArgumentException("Unknown option: " + args[i]);
            }
        }
        if (inputs.isEmpty() || output == null) {
            throw new IllegalArgumentException("Specify at least one --archive and exactly one --output.");
        }
        for (Path input : inputs) {
            if (input.getFileName() == null || !input.getFileName().toString().toLowerCase(Locale.ROOT).endsWith(".jar")) {
                throw new IllegalArgumentException("Expected a JAR archive: " + input);
            }
        }
        for (Path input : inputs) {
            if (input.equals(output) || (Files.exists(output) && Files.exists(input) && Files.isSameFile(input, output))) {
                throw new IllegalArgumentException("Output must not overwrite an input archive: " + input);
            }
        }
        if (Files.isDirectory(output) || Files.isDirectory(output, LinkOption.NOFOLLOW_LINKS)) {
            throw new IllegalArgumentException("Output is a directory: " + output);
        }

        Files.deleteIfExists(output);
        var archiveIdentities = new HashMap<Path, Archive>();
        for (Path input : inputs) {
            Path realPath = input.toRealPath();
            if (archiveIdentities.containsKey(realPath)) {
                continue;
            }
            var archiveDigest = sha256();
            try (var stream = new DigestInputStream(Files.newInputStream(realPath), archiveDigest)) {
                stream.transferTo(OutputStream.nullOutputStream());
            }
            archiveIdentities.put(realPath,
                    new Archive(realPath.getFileName().toString(), HexFormat.of().formatHex(archiveDigest.digest())));
        }
        var orderedInputs = archiveIdentities.entrySet().stream()
                .sorted(Comparator.comparing((Map.Entry<Path, Archive> e) -> e.getValue().name())
                        .thenComparing(e -> e.getValue().sha256()))
                .toList();
        var archives = new ArrayList<Archive>(orderedInputs.size());
        var classFacts = new ArrayList<ClassFacts>();
        var classNames = new HashSet<String>();
        for (var input : orderedInputs) {
            archives.add(input.getValue());
            classFacts.addAll(readArchive(input.getKey(), archives.size() - 1, classNames));
        }
        var descriptor = new Descriptor(1, MetadataExtractor.class.getPackage().getImplementationVersion(),
                JvmMetadataVersion.LATEST_STABLE_SUPPORTED.toString(),
                ClassReader.class.getPackage().getImplementationVersion(), archives,
                classFacts.stream().sorted(Comparator.comparing(ClassFacts::binaryName)).toList());
        Files.createDirectories(output.getParent());
        Path temporary = Files.createTempFile(output.getParent(), "kotlin-metadata-", ".tmp");
        try {
            try (var writer = Files.newBufferedWriter(temporary)) {
                JSON.toJson(descriptor, writer);
                writer.write('\n');
            }
            Files.move(temporary, output, StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING);
        } finally {
            Files.deleteIfExists(temporary);
        }
    }

    private static List<ClassFacts> readArchive(Path path, int archive, Set<String> classNames) throws IOException {
        try (var zip = new ZipFile(path.toFile())) {
            var classEntries = new ArrayList<java.util.zip.ZipEntry>();
            var entries = zip.entries();
            while (entries.hasMoreElements()) {
                var entry = entries.nextElement();
                String name = entry.getName();
                if (!entry.isDirectory() && name.endsWith(".class") && !name.equals("module-info.class")
                        && !name.startsWith("META-INF/")) {
                    classEntries.add(entry);
                }
            }
            List<ClassFacts> classes;
            try {
                classes = classEntries.parallelStream().map(entry -> readClass(zip, path, archive, entry)).toList();
            } catch (java.util.concurrent.CompletionException e) {
                if (e.getCause() instanceof IOException io) {
                    throw io;
                }
                if (e.getCause() instanceof RuntimeException runtime) {
                    throw runtime;
                }
                throw new IOException("Unable to read classes from " + path, e);
            }
            for (var facts : classes) {
                if (!classNames.add(facts.binaryName())) {
                    throw new IllegalArgumentException("Duplicate JVM class: " + facts.binaryName());
                }
            }
            return classes;
        } catch (java.util.zip.ZipException e) {
            throw new IOException("Invalid archive " + path + ": " + e.getMessage(), e);
        }
    }

    private static ClassFacts readClass(ZipFile zip, Path path, int archive, java.util.zip.ZipEntry entry) {
        try (var stream = zip.getInputStream(entry)) {
            byte[] bytes = stream.readAllBytes();
            var parsed = KotlinFacts.read(bytes);
            String owner = parsed.owner();
            var origin = new Origin(archive, entry.getName(), HexFormat.of().formatHex(sha256().digest(bytes)));
            return new ClassFacts(owner, origin, parsed.metadata());
        } catch (IOException | IllegalArgumentException | IndexOutOfBoundsException e) {
            throw new java.util.concurrent.CompletionException(
                    new IOException(path + "!" + entry.getName() + ": " + e.getMessage(), e));
        }
    }

    private static MessageDigest sha256() {
        try {
            return MessageDigest.getInstance("SHA-256");
        } catch (NoSuchAlgorithmException e) {
            throw new IllegalStateException(e);
        }
    }
}
