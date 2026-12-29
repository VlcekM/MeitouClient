using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.Loader;
using Meitou.Data;
using Meitou.Localisation;

namespace Meitou.Modding;

/// <summary>
/// Which of the game's <c>[Obsolete]</c> types and members a code mod was built against (docs/modding.md "Retiring a hook"), read from its
/// assemblies' metadata when it loads, so its author hears of a retirement without rebuilding and nothing is asked during play. The one source of
/// what is old is the attribute itself. Only a session with code mods reads anything.
/// </summary>
static class ModOldApi
{
    /// <summary>
    /// The game's assemblies whose members mods are built against.
    /// </summary>
    static readonly Assembly[] Contract =
    [
        typeof(Loc).Assembly, typeof(GameDatabase).Assembly, typeof(Simulation.World).Assembly, typeof(ModOldApi).Assembly,
    ];

    /// <summary>
    /// Every member a type itself declares.
    /// </summary>
    const BindingFlags Declared =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>
    /// The old members, read once.
    /// </summary>
    static readonly Lazy<OldMembers> Old = new(ReadOld);

    /// <summary>
    /// One log line per mod and old member it uses, sorted by member; none for a mod that uses none. <paramref name="assemblies"/> are the ones its
    /// manifest lists; the libraries they bring in from the mod's folder are read too. Never throws: an assembly that cannot be read gives a line
    /// saying so.
    /// </summary>
    public static List<string> Lines(string mod, IReadOnlyList<Assembly> assemblies)
    {
        var lines = new List<string>();
        var used = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var seen = new HashSet<Assembly>(assemblies);
        var queue = new Queue<Assembly>(assemblies);
        while (queue.TryDequeue(out var assembly))
        {
            try
            {
                foreach (var library in Collect(assembly, used))
                    if (seen.Add(library)) queue.Enqueue(library);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                lines.Add($"mod       {mod}: {assembly.GetName().Name} could not be checked for old parts of the game's code: {e.Message}");
            }
        }

        foreach (var (member, advice) in used)
            lines.Add($"mod       {mod}: uses {member}, which is old and may be removed. {advice}".TrimEnd());
        return lines;
    }

    #region What a mod uses

    /// <summary>
    /// Adds the old types and members <paramref name="assembly"/> names, overrides or implements to <paramref name="used"/>, and gives the mod's own
    /// libraries it refers to.
    /// </summary>
    static unsafe List<Assembly> Collect(Assembly assembly, SortedDictionary<string, string> used)
    {
        var old = Old.Value;
        if (old.ByToken.Count == 0 || !assembly.TryGetRawMetadata(out byte* blob, out int length)) return [];

        var md = new MetadataReader(blob, length);
        var module = assembly.ManifestModule;
        foreach (var handle in md.TypeReferences)
            if (old.Names.Contains(md.GetString(md.GetTypeReference(handle).Name))) Note(Resolved(module, handle), used);

        foreach (var handle in md.MemberReferences)
            if (old.Names.Contains(md.GetString(md.GetMemberReference(handle).Name))) NoteReference(module, md, handle, used);

        foreach (var handle in md.MethodDefinitions)
        {
            var method = md.GetMethodDefinition(handle);
            if ((method.Attributes & MethodAttributes.Virtual) != 0 && old.Names.Contains(md.GetString(method.Name)))
                Note((Resolved(module, handle) as MethodInfo)?.GetBaseDefinition(), used);
        }

        if (old.Interfaces.Count > 0)
        {
            foreach (var handle in md.TypeDefinitions)
                if (Resolved(module, handle) is Type { IsInterface: false } type) NoteImplemented(type, used);
        }

        return Libraries(assembly, md);
    }

    /// <summary>
    /// The assemblies <paramref name="assembly"/> refers to that come from the mod's own folder, listed in its manifest or not.
    /// </summary>
    static List<Assembly> Libraries(Assembly assembly, MetadataReader md)
    {
        var libraries = new List<Assembly>();
        if (AssemblyLoadContext.GetLoadContext(assembly) is not ModLoadContext context) return libraries;

        foreach (var handle in md.AssemblyReferences)
            if (context.FromFolder(md.GetString(md.GetAssemblyReference(handle).Name)) is { } library) libraries.Add(library);
        return libraries;
    }

    /// <summary>
    /// The type or member a token of the mod's names, or null when the game no longer has it (the mod then fails where it uses it;
    /// docs/modding.md "Versioning").
    /// </summary>
    static MemberInfo? Resolved(Module module, EntityHandle handle)
    {
        try
        {
            return module.ResolveMember(MetadataTokens.GetToken(handle));
        }
        catch (Exception e) when (e is ArgumentException or MissingMemberException or TypeLoadException or IOException or BadImageFormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Notes the member a reference names. One on a generic type is looked up on the type's definition instead of resolved: the mod's own type
    /// parameters may stand in the reference, and nothing can take their place that is sure to meet the game's constraints. Of overloads there,
    /// those with as many parameters count.
    /// </summary>
    static void NoteReference(Module module, MetadataReader md, MemberReferenceHandle handle, SortedDictionary<string, string> used)
    {
        var reference = md.GetMemberReference(handle);
        if (reference.Parent.Kind != HandleKind.TypeSpecification)
        {
            Note(Resolved(module, handle), used);
            return;
        }

        if (GenericDefinition(md, (TypeSpecificationHandle)reference.Parent) is not { } definition) return;
        if (Resolved(module, definition) is not Type type) return;

        int? parameters = ParameterCount(md.GetBlobReader(reference.Signature));
        foreach (var member in type.GetMember(md.GetString(reference.Name), Declared))
            if ((member as MethodBase)?.GetParameters().Length == parameters) Note(member, used);
    }

    /// <summary>
    /// The type a generic instance is made from; null for a specification of another kind (an array's).
    /// </summary>
    static EntityHandle? GenericDefinition(MetadataReader md, TypeSpecificationHandle handle)
    {
        var blob = md.GetBlobReader(md.GetTypeSpecification(handle).Signature);
        if (blob.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance) return null;
        if (blob.ReadSignatureTypeCode() != SignatureTypeCode.TypeHandle) return null;

        return blob.ReadTypeHandle();
    }

    /// <summary>
    /// How many parameters a member reference's signature takes; null for a field's.
    /// </summary>
    static int? ParameterCount(BlobReader signature)
    {
        var header = signature.ReadSignatureHeader();
        if (header.Kind != SignatureKind.Method) return null;

        if (header.IsGeneric) signature.ReadCompressedInteger();
        return signature.ReadCompressedInteger();
    }

    /// <summary>
    /// Notes the old interface members a mod's class provides, itself or through a base class, which it does without naming them. One left to the
    /// interface's own body, or by an abstract class to those derived from it, does not count.
    /// </summary>
    static void NoteImplemented(Type type, SortedDictionary<string, string> used)
    {
        foreach (var contract in type.GetInterfaces())
        {
            var definition = contract.IsGenericType ? contract.GetGenericTypeDefinition() : contract;
            if (!Old.Value.Interfaces.Contains(definition)) continue;

            var map = type.GetInterfaceMap(contract);
            for (int i = 0; i < map.TargetMethods.Length; i++)
                if (map.TargetMethods[i] is { DeclaringType.IsInterface: false }) Note(map.InterfaceMethods[i], used);
        }
    }

    /// <summary>
    /// Adds <paramref name="member"/> to <paramref name="used"/> when it is old.
    /// </summary>
    static void Note(MemberInfo? member, SortedDictionary<string, string> used)
    {
        if (member is not null && Old.Value.ByToken.TryGetValue((member.Module, member.MetadataToken), out var found))
            used[found.Name] = found.Advice;
    }

    #endregion

    #region What is old

    /// <summary>
    /// What the compiler's own <c>[Obsolete]</c>, on ref structs and on constructors of types with required members, says to older compilers: those
    /// are not old.
    /// </summary>
    const string CompilersOwn = "not supported in this version of your compiler";

    /// <summary>
    /// The game's old members by module and metadata token, each with the name and advice to show (a property's and an event's under their
    /// accessors, which are what a built mod names), and their bare names, to pass over the rest without resolving it.
    /// </summary>
    sealed class OldMembers
    {
        /// <summary>
        /// The old members.
        /// </summary>
        public Dictionary<(Module Module, int Token), (string Name, string Advice)> ByToken { get; } = [];

        /// <summary>
        /// Their metadata names.
        /// </summary>
        public HashSet<string> Names { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// The interfaces that declare one.
        /// </summary>
        public HashSet<Type> Interfaces { get; } = [];
    }

    /// <summary>
    /// Reads <see cref="Old"/> from the game's own metadata.
    /// </summary>
    static OldMembers ReadOld()
    {
        var old = new OldMembers();
        foreach (var assembly in Contract) AddOld(assembly, old);
        return old;
    }

    /// <summary>
    /// Adds the members of <paramref name="assembly"/> marked <c>[Obsolete]</c>, each with the attribute's message.
    /// </summary>
    static unsafe void AddOld(Assembly assembly, OldMembers old)
    {
        if (!assembly.TryGetRawMetadata(out byte* blob, out int length)) return;

        var md = new MetadataReader(blob, length);
        foreach (var handle in md.CustomAttributes)
        {
            var attribute = md.GetCustomAttribute(handle);
            if (!IsObsolete(md, attribute.Constructor)) continue;

            string advice = Message(md.GetBlobReader(attribute.Value));
            if (advice.Contains(CompilersOwn, StringComparison.Ordinal)) continue;
            if (Marked(assembly.ManifestModule, md, attribute.Parent) is { } member) Add(member, advice, old);
        }
    }

    /// <summary>
    /// Whether an attribute's constructor is one of <see cref="ObsoleteAttribute"/>'s.
    /// </summary>
    static bool IsObsolete(MetadataReader md, EntityHandle constructor)
    {
        if (constructor.Kind != HandleKind.MemberReference) return false;

        var parent = md.GetMemberReference((MemberReferenceHandle)constructor).Parent;
        return parent.Kind == HandleKind.TypeReference
            && md.StringComparer.Equals(md.GetTypeReference((TypeReferenceHandle)parent).Name, nameof(ObsoleteAttribute));
    }

    /// <summary>
    /// An <c>[Obsolete]</c> attribute's message, its first argument; empty when it has none.
    /// </summary>
    static string Message(BlobReader value)
    {
        // The two-byte prolog; without a message only the two-byte count of named arguments follows.
        value.ReadUInt16();
        return value.RemainingBytes > sizeof(ushort) ? value.ReadSerializedString() ?? "" : "";
    }

    /// <summary>
    /// The member a marked definition is; reflection resolves no property or event token, so those are found on their type.
    /// </summary>
    static MemberInfo? Marked(Module module, MetadataReader md, EntityHandle handle)
    {
        int token = MetadataTokens.GetToken(handle);
        switch (handle.Kind)
        {
            case HandleKind.TypeDefinition or HandleKind.MethodDefinition or HandleKind.FieldDefinition:
                return module.ResolveMember(token);

            case HandleKind.PropertyDefinition:
                var accessors = md.GetPropertyDefinition((PropertyDefinitionHandle)handle).GetAccessors();
                var owner = DeclaringType(module, accessors.Getter.IsNil ? accessors.Setter : accessors.Getter);
                return Array.Find(owner.GetProperties(Declared), p => p.MetadataToken == token);

            case HandleKind.EventDefinition:
                var source = DeclaringType(module, md.GetEventDefinition((EventDefinitionHandle)handle).GetAccessors().Adder);
                return Array.Find(source.GetEvents(Declared), e => e.MetadataToken == token);

            default:
                return null;
        }
    }

    /// <summary>
    /// The type a method is defined on.
    /// </summary>
    static Type DeclaringType(Module module, MethodDefinitionHandle method) =>
        module.ResolveMethod(MetadataTokens.GetToken(method))!.DeclaringType!;

    /// <summary>
    /// Adds one old member under what a built mod names: itself, or a property's or event's accessors.
    /// </summary>
    static void Add(MemberInfo member, string advice, OldMembers old)
    {
        string name = member is Type type ? ShownName(type) : ShownName(member.DeclaringType!) + "." + member.Name;
        MemberInfo[] named = member switch
        {
            PropertyInfo property => property.GetAccessors(nonPublic: true),
            EventInfo happening => [happening.AddMethod!, happening.RemoveMethod!],
            _ => [member],
        };
        foreach (var each in named)
        {
            old.ByToken[(each.Module, each.MetadataToken)] = (name, advice);
            old.Names.Add(each.Name);
        }

        if (member is not Type && member.DeclaringType is { IsInterface: true } contract) old.Interfaces.Add(contract);
    }

    /// <summary>
    /// A type's name for the log: with the types it is nested in, without its namespace or the count of its type parameters.
    /// </summary>
    static string ShownName(Type type)
    {
        string name = type.Name.Split('`')[0];
        return type.DeclaringType is { } outer ? ShownName(outer) + "." + name : name;
    }

    #endregion
}
