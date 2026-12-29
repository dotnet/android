package net.dot.android.tools.kotlin;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import kotlin.metadata.*;
import kotlin.metadata.jvm.*;
import org.objectweb.asm.AnnotationVisitor;
import org.objectweb.asm.ClassReader;
import org.objectweb.asm.ClassVisitor;
import org.objectweb.asm.FieldVisitor;
import org.objectweb.asm.MethodVisitor;
import org.objectweb.asm.Opcodes;

import static kotlin.metadata.Attributes.*;
import static kotlin.metadata.jvm.JvmExtensionsKt.*;

final class KotlinFacts {
    record Metadata(int kind, String version, int flags, String packageName, ClassDeclaration klass,
                    Declarations declarations, String facade, List<String> parts, Function lambda) {}
    record ClassDeclaration(String name, ClassKind kind, Visibility visibility, Modality modality, boolean data,
                            boolean funInterface, boolean valueClass, String companionObject, Type underlyingValueType,
                            List<ParameterType> typeParameters, List<Constructor> constructors) {}
    record Declarations(List<Function> functions, List<Property> properties, List<TypeAlias> typeAliases) {}
    record Constructor(Visibility visibility, boolean secondary, Slot signature, List<Parameter> parameters) {}
    record Function(String name, MemberKind kind, Visibility visibility, Slot signature, boolean suspend, boolean operator,
                    Type receiver, List<Type> contextReceivers, List<Parameter> contextParameters, Type returnType,
                    List<ParameterType> typeParameters, List<Parameter> parameters) {}
    record Property(String name, Visibility visibility, boolean mutable, boolean lateinit, Type receiver,
                    List<Type> contextReceivers, List<Parameter> contextParameters, Type returnType,
                    List<ParameterType> typeParameters, Slot field, Slot getter, Visibility getterVisibility,
                    Slot setter, Visibility setterVisibility, Slot annotationsMethod) {}
    record TypeAlias(String name, Visibility visibility, List<ParameterType> typeParameters, Type underlyingType,
                     Type expandedType) {}
    record Slot(String name, String descriptor, boolean present) {}
    record ClassResult(String owner, Metadata metadata) {}
    record Parameter(String name, Type type, Type varargElementType, boolean declaresDefaultValue) {}
    record ParameterType(int id, String name, KmVariance variance, List<Type> upperBounds) {}
    record Type(String classifierKind, String name, Integer parameterId, boolean nullable, boolean definitelyNonNull,
                boolean suspend, List<Argument> arguments, Type outerType, Type abbreviatedType,
                String flexibilityId, Type flexibleUpperBound) {
        static Type from(KmType type) {
            if (type == null) {
                return null;
            }
            var classifier = type.getClassifier();
            String kind;
            String name = null;
            Integer id = null;
            if (classifier instanceof KmClassifier.Class c) {
                kind = "class";
                name = c.getName();
            } else if (classifier instanceof KmClassifier.TypeAlias a) {
                kind = "alias";
                name = a.getName();
            } else if (classifier instanceof KmClassifier.TypeParameter p) {
                kind = "parameter";
                id = p.getId();
            } else {
                throw new IllegalArgumentException("Unsupported Kotlin classifier: " + classifier);
            }
            var flexible = type.getFlexibleTypeUpperBound();
            var arguments = new ArrayList<Argument>(type.getArguments().size());
            for (var argument : type.getArguments()) {
                arguments.add(new Argument(argument.getVariance(), from(argument.getType())));
            }
            return new Type(kind, name, id, isNullable(type), isDefinitelyNonNull(type), isSuspend(type),
                    arguments,
                    from(type.getOuterType()), from(type.getAbbreviatedType()),
                    flexible == null ? null : flexible.getTypeFlexibilityId(),
                    flexible == null ? null : from(flexible.getType()));
        }
    }
    record Argument(KmVariance variance, Type type) {}

    private static final String KOTLIN_METADATA = "Lkotlin/Metadata;";

    private final Map<String, Set<String>> methods;
    private final Map<String, Set<String>> fields;

    private KotlinFacts(Map<String, Set<String>> methods, Map<String, Set<String>> fields) {
        this.methods = methods;
        this.fields = fields;
    }

    static ClassResult read(byte[] bytes) {
        var reader = new ClassReader(bytes);
        String owner = reader.getClassName();
        if (!hasMetadata(reader)) {
            return new ClassResult(owner, null);
        }
        var capture = new ClassCapture();
        reader.accept(capture, ClassReader.SKIP_CODE | ClassReader.SKIP_DEBUG | ClassReader.SKIP_FRAMES);
        if (capture.metadata.isEmpty()) {
            return new ClassResult(owner, null);
        }
        if (capture.metadata.size() != 1) {
            throw new IllegalArgumentException("Duplicate Kotlin metadata on " + owner);
        }
        var facts = new KotlinFacts(capture.methods, capture.fields);
        int[] version = null;
        try {
            var values = capture.metadata.get(0);
            version = version(values);
            var header = JvmMetadataUtil.Metadata((Integer) values.get("k"), version, strings(values.get("d1")),
                    strings(values.get("d2")), (String) values.get("xs"), (String) values.get("pn"),
                    (Integer) values.get("xi"));
            return new ClassResult(owner, facts.parse(header));
        } catch (IllegalArgumentException | ClassCastException | ArrayStoreException e) {
            throw new IllegalArgumentException("Kotlin metadata " + Arrays.toString(version) + " on " + owner
                    + " (reader " + JvmMetadataVersion.LATEST_STABLE_SUPPORTED + "): " + e.getMessage(), e);
        }
    }

    private static boolean hasMetadata(ClassReader reader) {
        // The metadata descriptor is ASCII, so check the constant-pool bytes without decoding every member.
        for (int i = 1; i < reader.getItemCount(); i++) {
            int item = reader.getItem(i);
            if (item == 0 || reader.readByte(item - 1) != 1
                    || reader.readUnsignedShort(item) != KOTLIN_METADATA.length()) {
                continue;
            }
            int offset = item + 2;
            int j = 0;
            while (j < KOTLIN_METADATA.length() && reader.readByte(offset + j) == KOTLIN_METADATA.charAt(j)) {
                j++;
            }
            if (j == KOTLIN_METADATA.length()) {
                return true;
            }
        }
        return false;
    }

    private static final class ClassCapture extends ClassVisitor {
        final Map<String, Set<String>> methods = new HashMap<>();
        final Map<String, Set<String>> fields = new HashMap<>();
        final List<Map<String, Object>> metadata = new ArrayList<>(1);
        String owner;

        ClassCapture() {
            super(Opcodes.ASM9);
        }

        @Override
        public void visit(int version, int access, String name, String signature, String superName, String[] interfaces) {
            owner = name;
        }

        @Override
        public FieldVisitor visitField(int access, String name, String descriptor, String signature, Object value) {
            fields.computeIfAbsent(name, ignored -> new HashSet<>()).add(descriptor);
            return null;
        }

        @Override
        public MethodVisitor visitMethod(int access, String name, String descriptor, String signature,
                                        String[] exceptions) {
            methods.computeIfAbsent(name, ignored -> new HashSet<>()).add(descriptor);
            return null;
        }

        @Override
        public AnnotationVisitor visitAnnotation(String descriptor, boolean visible) {
            if (!KOTLIN_METADATA.equals(descriptor)) {
                return null;
            }
            var values = new HashMap<String, Object>();
            metadata.add(values);
            return new AnnotationVisitor(Opcodes.ASM9) {
                @Override
                public void visit(String name, Object value) {
                    if (values.putIfAbsent(name, value) != null) {
                        throw new IllegalArgumentException("Duplicate Kotlin metadata value " + name + " on " + owner);
                    }
                }

                @Override
                public AnnotationVisitor visitArray(String name) {
                    var array = new ArrayList<Object>();
                    if (values.putIfAbsent(name, array) != null) {
                        throw new IllegalArgumentException("Duplicate Kotlin metadata value " + name + " on " + owner);
                    }
                    return new AnnotationVisitor(Opcodes.ASM9) {
                        @Override
                        public void visit(String name, Object value) {
                            array.add(value);
                        }
                    };
                }
            };
        }
    }

    private Metadata parse(kotlin.Metadata header) {
        var metadata = KotlinClassMetadata.readStrict(header);
        ClassDeclaration klass = null;
        Declarations declarations = null;
        String facade = null;
        List<String> parts = null;
        Function lambda = null;
        if (metadata instanceof KotlinClassMetadata.Class c) {
            var km = c.getKmClass();
            var constructors = new ArrayList<Constructor>(km.getConstructors().size());
            for (var constructor : km.getConstructors()) {
                constructors.add(constructor(constructor));
            }
            klass = new ClassDeclaration(km.getName(), getKind(km), getVisibility(km), getModality(km), isData(km),
                    isFunInterface(km), isValue(km), km.getCompanionObject(), Type.from(km.getInlineClassUnderlyingType()),
                    typeParameters(km.getTypeParameters()), constructors);
            declarations = declarations(km);
        } else if (metadata instanceof KotlinClassMetadata.FileFacade f) {
            declarations = declarations(f.getKmPackage());
        } else if (metadata instanceof KotlinClassMetadata.MultiFileClassPart p) {
            facade = p.getFacadeClassName();
            declarations = declarations(p.getKmPackage());
        } else if (metadata instanceof KotlinClassMetadata.MultiFileClassFacade f) {
            parts = f.getPartClassNames();
        } else if (metadata instanceof KotlinClassMetadata.SyntheticClass s) {
            if (s.isLambda()) {
                lambda = function(s.getKmLambda().getFunction());
            }
        } else {
            throw new IllegalArgumentException("Unsupported Kotlin metadata kind " + header.k());
        }
        return new Metadata(header.k(), metadata.getVersion().toString(), metadata.getFlags(), header.pn(),
                klass, declarations, facade, parts, lambda);
    }

    private Declarations declarations(KmDeclarationContainer container) {
        var functions = new ArrayList<Function>(container.getFunctions().size());
        for (var function : container.getFunctions()) {
            functions.add(function(function));
        }
        var properties = new ArrayList<Property>(container.getProperties().size());
        for (var property : container.getProperties()) {
            properties.add(property(property));
        }
        var typeAliases = new ArrayList<TypeAlias>(container.getTypeAliases().size());
        for (var typeAlias : container.getTypeAliases()) {
            typeAliases.add(new TypeAlias(typeAlias.getName(), getVisibility(typeAlias),
                    typeParameters(typeAlias.getTypeParameters()), Type.from(typeAlias.getUnderlyingType()),
                    Type.from(typeAlias.getExpandedType())));
        }
        return new Declarations(functions, properties, typeAliases);
    }

    private Constructor constructor(KmConstructor c) {
        return new Constructor(getVisibility(c), isSecondary(c), method(getSignature(c)), parameters(c.getValueParameters()));
    }

    @SuppressWarnings("deprecation") // Older metadata uses context receivers rather than context parameters.
    private Function function(KmFunction f) {
        return new Function(f.getName(), getKind(f), getVisibility(f), method(getSignature(f)), isSuspend(f), isOperator(f),
                Type.from(f.getReceiverParameterType()), types(f.getContextReceiverTypes()),
                parameters(f.getContextParameters()), Type.from(f.getReturnType()), typeParameters(f.getTypeParameters()),
                parameters(f.getValueParameters()));
    }

    @SuppressWarnings("deprecation")
    private Property property(KmProperty p) {
        var field = getFieldSignature(p);
        return new Property(p.getName(), getVisibility(p), isVar(p), isLateinit(p), Type.from(p.getReceiverParameterType()),
                types(p.getContextReceiverTypes()), parameters(p.getContextParameters()),
                Type.from(p.getReturnType()), typeParameters(p.getTypeParameters()),
                field == null ? null : slot(field.getName(), field.getDescriptor(), fields),
                method(getGetterSignature(p)), getVisibility(p.getGetter()), method(getSetterSignature(p)),
                p.getSetter() == null ? null : getVisibility(p.getSetter()), method(getSyntheticMethodForAnnotations(p)));
    }

    private Slot method(JvmMethodSignature signature) {
        return signature == null ? null : slot(signature.getName(), signature.getDescriptor(), methods);
    }

    private static Slot slot(String name, String descriptor, Map<String, Set<String>> members) {
        var overloads = members.get(name);
        return new Slot(name, descriptor, overloads != null && overloads.contains(descriptor));
    }

    private static List<Parameter> parameters(List<KmValueParameter> parameters) {
        var result = new ArrayList<Parameter>(parameters.size());
        for (var parameter : parameters) {
            result.add(new Parameter(parameter.getName(), Type.from(parameter.getType()),
                    Type.from(parameter.getVarargElementType()), getDeclaresDefaultValue(parameter)));
        }
        return result;
    }

    private static List<ParameterType> typeParameters(List<KmTypeParameter> parameters) {
        var result = new ArrayList<ParameterType>(parameters.size());
        for (var parameter : parameters) {
            result.add(new ParameterType(parameter.getId(), parameter.getName(), parameter.getVariance(),
                    types(parameter.getUpperBounds())));
        }
        return result;
    }

    private static List<Type> types(List<KmType> types) {
        var result = new ArrayList<Type>(types.size());
        for (var type : types) {
            result.add(Type.from(type));
        }
        return result;
    }

    private static int[] version(Map<String, Object> values) {
        Object value = values.get("mv");
        if (value instanceof int[] version) {
            return version;
        }
        if (value == null) {
            return null;
        }
        var versionValues = (List<?>) value;
        int[] version = new int[versionValues.size()];
        for (int i = 0; i < version.length; i++) {
            version[i] = (Integer) versionValues.get(i);
        }
        return version;
    }

    private static String[] strings(Object value) {
        return value == null ? null : ((List<?>) value).toArray(String[]::new);
    }
}
