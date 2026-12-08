namespace Cedrix.Schema;

// The syntax tree of a schema, before name resolution.
internal sealed record PathRef(string Path, int Line, int Column);

internal sealed record NameDecl(string Name, int Line, int Column);

internal abstract record TypeAst(int Line, int Column);

internal sealed record PathTypeAst(string Path, int Line, int Column) : TypeAst(Line, Column);

internal sealed record SetTypeAst(TypeAst Element, int Line, int Column) : TypeAst(Line, Column);

// The JSON schema format has type forms that the text form cannot say (Cedrix choice). They are produced by
// JsonSchemaReader only; the text parser never produces them.

/// <summary>A JSON primitive: <c>Bool</c>, <c>Long</c> or <c>String</c>, never a common type or entity type of that name.</summary>
internal sealed record PrimitiveTypeAst(string Name, int Line, int Column) : TypeAst(Line, Column);

/// <summary>A reference to an entity type only (JSON <c>{"type": "Entity", "name": ...}</c>); a common type of the same name does not win.</summary>
internal sealed record EntityTypeAst(string Path, int Line, int Column) : TypeAst(Line, Column);

/// <summary>A reference to an extension type only (JSON <c>{"type": "Extension", "name": ...}</c>).</summary>
internal sealed record ExtensionTypeAst(string Name, int Line, int Column) : TypeAst(Line, Column);

internal sealed record AttributeAst(string Name, bool Required, TypeAst Type, int Line, int Column);

internal sealed record RecordTypeAst(IReadOnlyList<AttributeAst> Attributes, int Line, int Column) : TypeAst(Line, Column);

internal abstract record DeclAst;

internal sealed record EntityDeclAst(
    IReadOnlyList<NameDecl> Names,
    IReadOnlyList<PathRef> Parents,
    TypeAst? Attributes,
    TypeAst? Tags,
    IReadOnlyList<string>? EnumIds,
    bool IsExternal = false) : DeclAst;

/// <summary>A parent action: <c>Type</c> is null for a bare name (an action of the same namespace).</summary>
internal sealed record ActionRefAst(string? Type, string Id, int Line, int Column);

internal sealed record AppliesToAst(
    IReadOnlyList<PathRef> Principals,
    IReadOnlyList<PathRef> Resources,
    TypeAst? Context);

internal sealed record ActionDeclAst(
    IReadOnlyList<NameDecl> Names,
    IReadOnlyList<ActionRefAst> Parents,
    AppliesToAst? AppliesTo,
    bool IsExternal = false) : DeclAst;

internal sealed record TypeDeclAst(NameDecl Name, TypeAst Type) : DeclAst;

/// <summary>A namespace; <c>Name</c> is null for the declarations outside any namespace (the empty namespace).</summary>
internal sealed record NamespaceAst(PathRef? Name, IReadOnlyList<DeclAst> Decls);

/// <summary>
/// The recursive-descent parser of spec/docs/_schema/human-readable-schema-grammar.md. One method per production.
/// Annotations are parsed and dropped (Cedrix choice).
/// </summary>
internal sealed class SchemaParser
{
    // spec/docs/_schema/human-readable-schema-grammar.md, "RESERVED"
    private static readonly HashSet<string> Reserved =
        ["true", "false", "if", "then", "else", "in", "like", "has", "is", "__cedar"];

    // spec/docs/_schema/human-readable-schema-grammar.md, "TYPERESERVED"
    private static readonly HashSet<string> TypeReserved =
        ["Bool", "Boolean", "Entity", "Extension", "Long", "Record", "Set", "String"];

    // At most 100 diagnostics per text; parsing stops at the 100th.
    private const int MaxErrors = 100;

    private readonly List<SchemaToken> tokens;
    private readonly HashSet<(int Line, int Column)> lexicalPositions;
    private readonly List<SchemaError> errors = new();
    private int position;

    // The most nested 'Set<' and '{' of types; deeper nesting is an error.
    private const int MaxTypeNesting = 100;
    private int typeNesting;

    // The first error of the declaration being parsed; recorded and cleared by Record.
    private SchemaError? error;

    private SchemaParser(List<SchemaToken> tokens, List<SchemaError> lexical)
    {
        this.tokens = tokens;
        lexicalPositions = lexical.Select(e => (e.Line, e.Column)).ToHashSet();
    }

    /// <summary>
    /// Parses schema text into namespaces. Returns every syntax error found, lexical and grammatical, in source order and
    /// at most 100 (empty on success; the namespaces are then complete, and empty on failure). After an error the parser
    /// resumes at the next declaration.
    /// </summary>
    public static List<SchemaError> Parse(string text, out List<NamespaceAst> namespaces)
    {
        namespaces = new List<NamespaceAst>();
        // At a lexical error the lexer places an end marker (Cedrix choice): the tokens before it parse as they
        // would without the rest of the text, so that a parse error before the marker comes first. A parse error at the
        // marker itself is not reported: the lexical error stands for it.
        var lexical = SchemaLexer.Tokenize(text, MaxErrors, out var tokens);
        var parser = new SchemaParser(tokens, lexical);
        parser.Schema(namespaces);
        if (lexical.Count == 0 && parser.errors.Count == 0)
        {
            return parser.errors;
        }
        namespaces = new List<NamespaceAst>();
        // A stable sort keeps a lexical error before a parse error at the same position; that parse error is dropped.
        var all = lexical.Concat(parser.errors).OrderBy(e => e.Line).ThenBy(e => e.Column).ToList();
        var result = new List<SchemaError>(Math.Min(all.Count, MaxErrors));
        foreach (var e in all)
        {
            if (result.Count == MaxErrors)
            {
                break;
            }
            if (result.Count == 0 || result[^1].Line != e.Line || result[^1].Column != e.Column)
            {
                result.Add(e);
            }
        }
        return result;
    }

    private SchemaToken Current => tokens[position];

    private bool AtEnd => position == tokens.Count - 1;

    private bool Full => errors.Count >= MaxErrors;

    // Moves the error of the declaration just parsed to the list, unless it is at a lexical error's end marker.
    private void Record()
    {
        var e = error!;
        error = null;
        if (!lexicalPositions.Contains((e.Line, e.Column)))
        {
            errors.Add(e);
        }
    }

    // After an error in the declaration that started at token 'start': skips tokens up to 'entity', 'action', 'type',
    // 'namespace', 'external' or '@' at the brace depth where declarations start, or up to the '}' that closes the current namespace
    // (not consumed). Moves at least one token past 'start', so that every round moves forward.
    private void Recover(int start, bool inNamespace)
    {
        var depth = 0;
        for (var i = start; i < position; i++)
        {
            depth += BraceDelta(tokens[i]);
        }
        if (position == start && !AtEnd)
        {
            depth += BraceDelta(Current);
            position++;
        }
        while (!AtEnd)
        {
            var t = Current;
            if (depth <= 0)
            {
                if (IsWord("entity") || IsWord("action") || IsWord("type") || IsWord("namespace") || IsWord("external") || IsPunct("@"))
                {
                    return;
                }
                if (inNamespace && IsPunct("}"))
                {
                    return;
                }
            }
            depth = Math.Max(0, depth + BraceDelta(t));
            position++;
        }
    }

    private static int BraceDelta(SchemaToken t) =>
        t.Kind != SchemaTokenKind.Punctuation ? 0 : t.Text == "{" ? 1 : t.Text == "}" ? -1 : 0;

    private bool Fail(string message, SchemaToken? at = null)
    {
        if (error is null)
        {
            var t = at ?? Current;
            error = new SchemaError(message, t.Line, t.Column);
        }
        return false;
    }

    private bool IsPunct(string p) => Current.Kind == SchemaTokenKind.Punctuation && Current.Text == p;

    private bool IsWord(string w) => Current.Kind == SchemaTokenKind.Identifier && Current.Text == w;

    private bool Accept(string p)
    {
        if (IsPunct(p))
        {
            position++;
            return true;
        }
        return false;
    }

    private bool AcceptWord(string w)
    {
        if (IsWord(w))
        {
            position++;
            return true;
        }
        return false;
    }

    private bool Expect(string p)
    {
        if (Accept(p))
        {
            return true;
        }
        return Fail($"expected '{p}' but found {Describe(Current)}");
    }

    private static string Describe(SchemaToken t) => t.Kind == SchemaTokenKind.EndOfInput ? "end of input" : $"'{t.Text}'";

    // Schema := {Namespace}
    private void Schema(List<NamespaceAst> namespaces)
    {
        var loose = new List<DeclAst>();
        while (!Full && !AtEnd)
        {
            if (Current.Kind == SchemaTokenKind.EndOfInput)
            {
                // The end marker of a lexical error between declarations.
                position++;
                continue;
            }
            var start = position;
            var decl = Namespace(namespaces);
            if (decl is not null)
            {
                loose.Add(decl);
            }
            if (error is not null)
            {
                Record();
                Recover(start, false);
            }
        }
        if (errors.Count == 0 && loose.Count > 0)
        {
            // Declarations outside a namespace are in the empty namespace (human-readable-schema.md line 30).
            namespaces.Add(new NamespaceAst(null, loose));
        }
    }

    // Namespace := (Annotations 'namespace' Path '{' {Decl} '}') | Decl. Returns the Decl, or null for a namespace.
    private DeclAst? Namespace(List<NamespaceAst> namespaces)
    {
        Annotations();
        if (error is not null)
        {
            return null;
        }
        if (IsWord("namespace"))
        {
            position++;
            var name = Path(false, "a namespace name");
            if (name is null || !Expect("{"))
            {
                return null;
            }
            var decls = new List<DeclAst>();
            while (!IsPunct("}"))
            {
                if (Full)
                {
                    return null;
                }
                var start = position;
                if (Current.Kind == SchemaTokenKind.EndOfInput)
                {
                    Fail("expected '}' but found end of input");
                    if (AtEnd)
                    {
                        return null;
                    }
                }
                else
                {
                    var decl = Decl();
                    if (decl is not null)
                    {
                        decls.Add(decl);
                    }
                }
                if (error is not null)
                {
                    Record();
                    Recover(start, true);
                }
            }
            position++;
            namespaces.Add(new NamespaceAst(name, decls));
            return null;
        }
        return Decl(true);
    }

    // Annotation := '@' ANYIDENT ['(' STR ')']; Annotations := {Annotation}
    private void Annotations()
    {
        while (error is null && Accept("@"))
        {
            if (Current.Kind != SchemaTokenKind.Identifier)
            {
                Fail($"expected an annotation name but found {Describe(Current)}");
                return;
            }
            position++;
            if (Accept("("))
            {
                if (Current.Kind != SchemaTokenKind.String)
                {
                    Fail($"expected a string but found {Describe(Current)}");
                    return;
                }
                position++;
                Expect(")");
            }
        }
    }

    // Decl := Entity | Action | TypeDecl. When annotationsRead is false the annotations are read here.
    private DeclAst? Decl(bool annotationsRead = false)
    {
        if (!annotationsRead)
        {
            Annotations();
            if (error is not null)
            {
                return null;
            }
        }
        if (IsWord("entity"))
        {
            return Entity(false);
        }
        if (IsWord("action"))
        {
            return Action(false);
        }
        if (IsWord("type"))
        {
            return TypeDecl();
        }
        if (IsWord("external"))
        {
            // human-readable-schema-grammar.md lines 42 and 44: only entities and actions can be external.
            position++;
            if (IsWord("entity"))
            {
                return Entity(true);
            }
            if (IsWord("action"))
            {
                return Action(true);
            }
            Fail($"expected 'entity' or 'action' after 'external' but found {Describe(Current)}");
            return null;
        }
        Fail($"expected 'entity', 'action' or 'type' but found {Describe(Current)}");
        return null;
    }

    // Entity := 'entity' Idents ['in' EntOrTyps] [['='] RecType] ['tags' Type] ';'
    //         | 'entity' Idents 'enum' '[' STR {',' STR} ']' ';'
    //         | 'external' 'entity' Idents ['in' EntOrTyps] ';'   ('external' is consumed by Decl)
    private EntityDeclAst? Entity(bool external)
    {
        position++;
        var names = Idents();
        if (names is null)
        {
            return null;
        }
        if (!external && AcceptWord("enum"))
        {
            if (!Expect("["))
            {
                return null;
            }
            var ids = new List<string>();
            do
            {
                if (Current.Kind != SchemaTokenKind.String)
                {
                    Fail($"expected a string but found {Describe(Current)}");
                    return null;
                }
                ids.Add(Current.Text);
                position++;
            }
            while (Accept(","));
            if (!Expect("]") || !Expect(";"))
            {
                return null;
            }
            return new EntityDeclAst(names, [], null, null, ids);
        }

        IReadOnlyList<PathRef> parents = [];
        if (AcceptWord("in"))
        {
            var list = EntOrTyps();
            if (list is null)
            {
                return null;
            }
            parents = list;
        }
        if (external)
        {
            return Expect(";") ? new EntityDeclAst(names, parents, null, null, null, true) : null;
        }
        RecordTypeAst? attributes = null;
        var equals = Accept("=");
        if (equals || IsPunct("{"))
        {
            attributes = RecType();
            if (attributes is null)
            {
                return null;
            }
        }
        TypeAst? tags = null;
        if (AcceptWord("tags"))
        {
            tags = Type();
            if (tags is null)
            {
                return null;
            }
        }
        if (!Expect(";"))
        {
            return null;
        }
        return new EntityDeclAst(names, parents, attributes, tags, null);
    }

    // Action := 'action' Names ['in' RefOrRefs] [AppliesTo] ';'
    //         | 'external' 'action' Names ['in' RefOrRefs] ';'   ('external' is consumed by Decl)
    private ActionDeclAst? Action(bool external)
    {
        position++;
        var names = new List<NameDecl>();
        do
        {
            var name = Name("an action name");
            if (name is null)
            {
                return null;
            }
            names.Add(name);
        }
        while (Accept(","));

        var parents = new List<ActionRefAst>();
        if (AcceptWord("in"))
        {
            if (Accept("["))
            {
                // Refs := Ref {',' Ref}; the list is not empty (RefOrRefs, grammar line 57).
                do
                {
                    var r = Ref();
                    if (r is null)
                    {
                        return null;
                    }
                    parents.Add(r);
                }
                while (Accept(","));
                if (!Expect("]"))
                {
                    return null;
                }
            }
            else
            {
                var r = Ref();
                if (r is null)
                {
                    return null;
                }
                parents.Add(r);
            }
        }

        AppliesToAst? applies = null;
        if (!external && IsWord("appliesTo"))
        {
            applies = AppliesTo();
            if (applies is null)
            {
                return null;
            }
        }
        return Expect(";") ? new ActionDeclAst(names, parents, applies, external) : null;
    }

    // Ref := Path '::' STR | Name
    private ActionRefAst? Ref()
    {
        var first = Current;
        if (first.Kind == SchemaTokenKind.String)
        {
            position++;
            return new ActionRefAst(null, first.Text, first.Line, first.Column);
        }
        if (first.Kind != SchemaTokenKind.Identifier || Reserved.Contains(first.Text))
        {
            Fail($"expected an action name but found {Describe(first)}");
            return null;
        }
        position++;
        var path = first.Text;
        while (Accept("::"))
        {
            if (Current.Kind == SchemaTokenKind.String)
            {
                var id = Current.Text;
                position++;
                return new ActionRefAst(path, id, first.Line, first.Column);
            }
            if (Current.Kind != SchemaTokenKind.Identifier || (Reserved.Contains(Current.Text) && Current.Text != "__cedar"))
            {
                Fail($"expected an identifier or a string but found {Describe(Current)}");
                return null;
            }
            path += "::" + Current.Text;
            position++;
        }
        if (path.Contains("::"))
        {
            Fail($"expected '::' followed by a string but found {Describe(Current)}");
            return null;
        }
        return new ActionRefAst(null, path, first.Line, first.Column);
    }

    // TypeDecl := 'type' TYPENAME '=' Type ';'
    private TypeDeclAst? TypeDecl()
    {
        position++;
        var t = Current;
        if (t.Kind != SchemaTokenKind.Identifier || Reserved.Contains(t.Text) || TypeReserved.Contains(t.Text))
        {
            // TYPENAME := IDENT - TYPERESERVED (human-readable-schema-grammar.md lines 67 and 72).
            Fail($"expected a type name but found {Describe(t)}");
            return null;
        }
        position++;
        if (!Expect("="))
        {
            return null;
        }
        var type = Type();
        if (type is null || !Expect(";"))
        {
            return null;
        }
        return new TypeDeclAst(new NameDecl(t.Text, t.Line, t.Column), type);
    }

    // Type := Path | SetType | RecType; SetType := 'Set' '<' Type '>'
    // 'Set<' and '{' nest without a limit in the grammar; the depth is counted so that deep input yields a diagnostic.
    private TypeAst? Type()
    {
        if (typeNesting == MaxTypeNesting)
        {
            Fail("nesting too deep");
            return null;
        }
        typeNesting++;
        try
        {
            return NestedType();
        }
        finally
        {
            typeNesting--;
        }
    }

    private TypeAst? NestedType()
    {
        var t = Current;
        if (IsPunct("{"))
        {
            return RecType();
        }
        if (IsWord("Set") && tokens[position + 1].Kind == SchemaTokenKind.Punctuation && tokens[position + 1].Text == "<")
        {
            position += 2;
            var element = Type();
            if (element is null || !Expect(">"))
            {
                return null;
            }
            return new SetTypeAst(element, t.Line, t.Column);
        }
        var path = Path(true, "a type");
        return path is null ? null : new PathTypeAst(path.Path, path.Line, path.Column);
    }

    // RecType := '{' [AttrDecls] '}'; AttrDecls := Annotations Name ['?'] ':' Type [',' | ',' AttrDecls]
    private RecordTypeAst? RecType()
    {
        var open = Current;
        if (!Expect("{"))
        {
            return null;
        }
        var attributes = new List<AttributeAst>();
        while (true)
        {
            Annotations();
            if (error is not null)
            {
                return null;
            }
            if (IsPunct("}"))
            {
                position++;
                return new RecordTypeAst(attributes, open.Line, open.Column);
            }
            var name = Name("an attribute name");
            if (name is null)
            {
                return null;
            }
            var optional = Accept("?");
            if (!Expect(":"))
            {
                return null;
            }
            var type = Type();
            if (type is null)
            {
                return null;
            }
            attributes.Add(new AttributeAst(name.Name, !optional, type, name.Line, name.Column));
            if (!Accept(",") && !IsPunct("}"))
            {
                Fail($"expected ',' or '}}' but found {Describe(Current)}");
                return null;
            }
        }
    }

    // AppliesTo := 'appliesTo' '{' AppDecls '}'
    // AppDecls := ('principal' | 'resource') ':' EntOrTyps [',' | ',' AppDecls] | 'context' ':' (Path | RecType) [',' | ',' AppDecls]
    private AppliesToAst? AppliesTo()
    {
        var keyword = Current;
        position++;
        if (!Expect("{"))
        {
            return null;
        }
        IReadOnlyList<PathRef>? principals = null;
        IReadOnlyList<PathRef>? resources = null;
        TypeAst? context = null;
        var seenContext = false;
        while (!IsPunct("}"))
        {
            var key = Current;
            if (key.Kind != SchemaTokenKind.Identifier || key.Text is not ("principal" or "resource" or "context"))
            {
                Fail($"expected 'principal', 'resource' or 'context' but found {Describe(key)}");
                return null;
            }
            position++;
            if (!Expect(":"))
            {
                return null;
            }
            if (key.Text == "context")
            {
                if (seenContext)
                {
                    Fail("duplicate 'context'", key);
                    return null;
                }
                seenContext = true;
                if (IsPunct("{"))
                {
                    context = RecType();
                }
                else
                {
                    var p = Path(true, "a context type");
                    context = p is null ? null : new PathTypeAst(p.Path, p.Line, p.Column);
                }
                if (context is null)
                {
                    return null;
                }
            }
            else
            {
                var list = EntOrTyps();
                if (list is null)
                {
                    return null;
                }
                // spec/docs/_schema/human-readable-schema.md line 168: a non-empty list of entity types.
                if (list.Count == 0)
                {
                    Fail($"'{key.Text}' must be an entity type or a non-empty list of entity types", key);
                    return null;
                }
                if (key.Text == "principal")
                {
                    if (principals is not null)
                    {
                        Fail("duplicate 'principal'", key);
                        return null;
                    }
                    principals = list;
                }
                else
                {
                    if (resources is not null)
                    {
                        Fail("duplicate 'resource'", key);
                        return null;
                    }
                    resources = list;
                }
            }
            if (!Accept(",") && !IsPunct("}"))
            {
                Fail($"expected ',' or '}}' but found {Describe(Current)}");
                return null;
            }
        }
        position++;
        // human-readable-schema.md line 168: 'principal' and 'resource' are required in 'appliesTo'.
        if (principals is null)
        {
            Fail("'appliesTo' requires 'principal'", keyword);
            return null;
        }
        if (resources is null)
        {
            Fail("'appliesTo' requires 'resource'", keyword);
            return null;
        }
        return new AppliesToAst(principals, resources, context);
    }

    // EntOrTyps := EntType | '[' [EntTypes] ']'; EntTypes := Path {',' Path}
    private List<PathRef>? EntOrTyps()
    {
        var list = new List<PathRef>();
        if (Accept("["))
        {
            if (Accept("]"))
            {
                return list;
            }
            do
            {
                var p = Path(true, "an entity type");
                if (p is null)
                {
                    return null;
                }
                list.Add(p);
            }
            while (Accept(","));
            return Expect("]") ? list : null;
        }
        var single = Path(true, "an entity type");
        if (single is null)
        {
            return null;
        }
        list.Add(single);
        return list;
    }

    // Idents := IDENT {',' IDENT}
    private List<NameDecl>? Idents()
    {
        var names = new List<NameDecl>();
        do
        {
            var t = Current;
            if (t.Kind != SchemaTokenKind.Identifier || Reserved.Contains(t.Text))
            {
                Fail($"expected an identifier but found {Describe(t)}");
                return null;
            }
            position++;
            names.Add(new NameDecl(t.Text, t.Line, t.Column));
        }
        while (Accept(","));
        return names;
    }

    // Name := IDENT | STR
    private NameDecl? Name(string what)
    {
        var t = Current;
        if (t.Kind == SchemaTokenKind.String || (t.Kind == SchemaTokenKind.Identifier && !Reserved.Contains(t.Text)))
        {
            position++;
            return new NameDecl(t.Text, t.Line, t.Column);
        }
        Fail($"expected {what} but found {Describe(t)}");
        return null;
    }

    // Path := IDENT {'::' IDENT}. A type reference may start with the reserved '__cedar' (human-readable-schema.md,
    // "Type name disambiguation"); a declared namespace name may not (human-readable-schema.md, "Namespace").
    private PathRef? Path(bool allowBuiltinNamespace, string what)
    {
        var first = Current;
        if (first.Kind != SchemaTokenKind.Identifier
            || (Reserved.Contains(first.Text) && !(allowBuiltinNamespace && first.Text == "__cedar")))
        {
            Fail($"expected {what} but found {Describe(first)}");
            return null;
        }
        position++;
        var path = first.Text;
        while (IsPunct("::") && tokens[position + 1].Kind == SchemaTokenKind.Identifier)
        {
            position++;
            var part = Current;
            if (Reserved.Contains(part.Text))
            {
                Fail($"expected an identifier but found {Describe(part)}");
                return null;
            }
            path += "::" + part.Text;
            position++;
        }
        return new PathRef(path, first.Line, first.Column);
    }
}
