# Non-hiding scalar constructor hierarchies (C0-H)

Package-only read-first generated Default/Metadata fixture:8cases each. Packet has a public
selected constructor, public abstract base key with bound throwing setter, public middle
remaining scalar, and derived remaining scalars. Base XmlRoot/mappings inherit; base constructor
markers do not select derived factories. TextBase/ScalarRecord (an ordinary class, despite its
historical fixture name) checks inherited bound arguments plus always-present remaining Text.
ThrowBase/ThrowPacket checks base effects before exact terminal derived fault. Clock and legacy
marked-zero retain previous behavior. Independent XML/presence/security/duplicates/source-faults,
borrowed transports and typed defaults remain explicit; no caller initializer/manual rescue roots.

This new generated profile requires source-backed symbols for EVERY nonobject class in its
public nonnested nongeneric hierarchy, and rejects repeated CLR property metadata names across
levels (including ignored/private/static/override names). PE-only inherited roots/bases are
not admitted because private hiders can be absent from imported symbols. Existing flat imported
and legacy public0 support are unchanged. Reflection uses complete runtime hierarchy facts but
its discovery profile is JIT-only. Explicit trusted metadata has its own existing authority.

The coordinator publishes and runs JIT/fulltrim/AOT on10.0.8, retaining actual counts/warnings
and exact package/image/cache pins. Finite generated success is not general AOT, clean-linker,
disabled reflection, compiler-host breadth, preservation necessity or performance evidence.
Total32scalar slots is not a physical payload/CPU/type-depth/work budget; nested/fullC1 plans,
nonpublic constructor selection, property hiding/override resolution and imported hierarchy
admission remain separate. This project is not in the solution. See [criterion](https://github.com/ChaseDRedmon/System.Text.Xml/issues/6#issuecomment-6995936634).
