using System.Numerics;
using Content.Shared.Humanoid.Prototypes;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Shared._Eclipse.ImperialResponse;

[Prototype]
public sealed partial class ImperialDetachmentPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField(required: true)]
    public LocId Name;

    [DataField(required: true)]
    public SpriteSpecifier Icon = default!;

    [DataField(required: true)]
    public ResPath Shuttle;

    [DataField]
    public LocId? Announcement;

    [DataField(required: true)]
    public List<ImperialDetachmentMember> Members = [];
}

[DataDefinition]
public sealed partial class ImperialDetachmentMember
{
    [DataField(required: true)]
    public ProtoId<RandomHumanoidSettingsPrototype> Settings;

    [DataField(required: true)]
    public LocId Name;

    [DataField(required: true)]
    public Vector2 Position;
}
