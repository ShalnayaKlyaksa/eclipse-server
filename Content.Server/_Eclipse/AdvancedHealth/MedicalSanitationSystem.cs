using Content.Server._Eclipse.Industrial;
using Content.Server.Power.Components;
using Content.Shared._Eclipse.AdvancedHealth;
using Content.Shared._Eclipse.Industrial;
using Content.Shared.Examine;
using Content.Shared.Interaction;
using Content.Shared.Interaction.Events;
using Content.Shared.Popups;
using Content.Shared.Power;

namespace Content.Server._Eclipse.AdvancedHealth;

public sealed class MedicalSanitationSystem : EntitySystem
{
    [Dependency] private readonly RoomSanitationSystem _rooms = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private readonly SharedAppearanceSystem _appearance = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<MedicalSanitationReaderComponent, UseInHandEvent>(OnUse);
        SubscribeLocalEvent<MedicalSanitationReaderComponent, ActivateInWorldEvent>(OnActivate);
        SubscribeLocalEvent<MedicalSanitationReaderComponent, ExaminedEvent>(OnExamine);
        SubscribeLocalEvent<MedicalSanitationReaderComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<MedicalSanitationReaderComponent, AnchorStateChangedEvent>(OnAnchorChanged);
        SubscribeLocalEvent<MedicalSanitationReaderComponent, PowerChangedEvent>(OnPowerChanged);
        SubscribeLocalEvent<MedicalSanitationReaderComponent, RoomSanitationChangedEvent>(OnReadingChanged);
    }

    private bool CanRead(Entity<MedicalSanitationReaderComponent> reader)
        => !reader.Comp.RequiresPower || Transform(reader).Anchored
            && TryComp<ApcPowerReceiverComponent>(reader, out var power) && power.Powered;

    private string Report(Entity<MedicalSanitationReaderComponent> reader, EntityUid location)
    {
        if (!CanRead(reader))
            return Loc.GetString("medical-sanitation-offline");

        var (grade, cleanliness) = _rooms.GetReading(location);
        return Loc.GetString("medical-sanitation-reading", ("grade", grade), ("cleanliness", (int) cleanliness));
    }

    private void OnUse(Entity<MedicalSanitationReaderComponent> reader, ref UseInHandEvent args)
    {
        if (args.Handled || reader.Comp.RequiresPower)
            return;

        args.Handled = true;
        _popup.PopupEntity(Report(reader, args.User), args.User, args.User);
    }

    private void OnActivate(Entity<MedicalSanitationReaderComponent> reader, ref ActivateInWorldEvent args)
    {
        if (args.Handled || !reader.Comp.RequiresPower)
            return;

        args.Handled = true;
        _popup.PopupEntity(Report(reader, reader), reader, args.User);
    }

    private void OnExamine(Entity<MedicalSanitationReaderComponent> reader, ref ExaminedEvent args)
    {
        if (reader.Comp.RequiresPower)
            args.PushText(Report(reader, reader));
    }

    private void OnMapInit(Entity<MedicalSanitationReaderComponent> reader, ref MapInitEvent args) => UpdateAppearance(reader);
    private void OnAnchorChanged(Entity<MedicalSanitationReaderComponent> reader, ref AnchorStateChangedEvent args) => UpdateAppearance(reader);
    private void OnPowerChanged(Entity<MedicalSanitationReaderComponent> reader, ref PowerChangedEvent args) => UpdateAppearance(reader);
    private void OnReadingChanged(Entity<MedicalSanitationReaderComponent> reader, ref RoomSanitationChangedEvent args) => UpdateAppearance(reader);

    private void UpdateAppearance(Entity<MedicalSanitationReaderComponent> reader)
    {
        if (reader.Comp.RequiresPower)
            _appearance.SetData(reader, MedicalSanitationVisuals.Grade, CanRead(reader) ? _rooms.GetReading(reader).Grade : -1);
    }
}
