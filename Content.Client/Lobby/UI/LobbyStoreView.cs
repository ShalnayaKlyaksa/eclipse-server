using System.Linq;
using System.Numerics;
using Content.Client.Eclipse.Economy;
using Content.Client.MainMenu.UI;
using Content.Client.PDA;
using Content.Shared.PDA;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;

namespace Content.Client.Lobby.UI;

internal sealed class LobbyStoreView : BoxContainer
{
    internal const string MeritsIcon = "/Textures/Eclipse/MainMenu/merit.png";
    internal const string ShardsIcon = "/Textures/Eclipse/MainMenu/shard.png";

    private const int CatalogGap = 12;
    private static readonly Color Muted = Color.FromHex("#BDB7AE");
    private static readonly Color Owned = Color.FromHex("#A4CCB5");

    private readonly PdaCosmeticsClientSystem _store;
    private readonly EclipseCurrencyClientSystem _wallet;
    private readonly Label _meritsBalance = new() { StyleIdentifier = MainMenuControl.StyleIdentifierScore };
    private readonly Label _shardsBalance = new() { StyleIdentifier = MainMenuControl.StyleIdentifierScore };
    private readonly RichTextLabel _status = new();
    private readonly BoxContainer _header = new() { SeparationOverride = CatalogGap };
    private readonly BoxContainer _studioDetails = new() { Orientation = LayoutOrientation.Vertical, SeparationOverride = 8 };
    private readonly BoxContainer _studioLayout = new() { SeparationOverride = 18 };
    private readonly GridContainer _wallpapers = new() { HSeparationOverride = CatalogGap, VSeparationOverride = CatalogGap };
    private readonly Label _wallpaperHeading = Heading("pda-os-settings-wallpaper");
    private readonly Label _appsHeading = Heading("eclipse-lobby-store-apps");
    private readonly BoxContainer _apps = new() { Orientation = LayoutOrientation.Vertical, SeparationOverride = CatalogGap };
    private readonly ScrollContainer _scroll = new() { HScrollEnabled = false, VerticalExpand = true };
    private readonly List<ItemCard> _cards = new();
    private readonly Button _catalogTab;
    private readonly Button _collectionTab;
    private Popup? _confirmation;
    private bool _collectionOnly;

    private int Merits => _wallet.HasBalance ? _wallet.Merits : _store.Merits;
    private int Shards => _wallet.HasBalance ? _wallet.Shards : _store.Shards;

    public LobbyStoreView(PdaCosmeticsClientSystem store, EclipseCurrencyClientSystem wallet)
    {
        _store = store;
        _wallet = wallet;
        Orientation = LayoutOrientation.Vertical;
        SeparationOverride = CatalogGap;
        VerticalExpand = true;

        var title = new BoxContainer
        {
            Orientation = LayoutOrientation.Vertical,
            SeparationOverride = 4,
            HorizontalExpand = true,
            VerticalAlignment = VAlignment.Center,
            Children =
            {
                new Label
                {
                    Text = Loc.GetString("eclipse-lobby-store-title"),
                    StyleIdentifier = MainMenuControl.StyleIdentifierRoadmapTitle,
                    ClipText = true,
                },
                Description("eclipse-lobby-store-subtitle"),
            },
        };
        var balances = new GridContainer { Columns = 2, HSeparationOverride = 8 };
        balances.AddChild(WalletCard(MeritsIcon, "eclipse-lobby-store-merits", _meritsBalance));
        balances.AddChild(WalletCard(ShardsIcon, "eclipse-lobby-store-shards", _shardsBalance));
        _header.AddChild(title);
        _header.AddChild(balances);
        AddChild(_header);

        _catalogTab = ActionButton("eclipse-lobby-store-catalog", MainMenuControl.StyleIdentifierTabButtonActive);
        _collectionTab = ActionButton("eclipse-lobby-store-collection", MainMenuControl.StyleIdentifierTabButton);
        _catalogTab.OnPressed += _ => ShowCollection(false);
        _collectionTab.OnPressed += _ => ShowCollection(true);
        AddChild(new BoxContainer { SeparationOverride = 4, Children = { _catalogTab, _collectionTab } });
        AddChild(_status);

        var products = new BoxContainer
        {
            Orientation = LayoutOrientation.Vertical,
            SeparationOverride = CatalogGap,
            Margin = new Thickness(0, 0, 12, 4),
        };
        foreach (var item in PdaCosmetics.Catalog)
        {
            var card = BuildCard(item);
            _cards.Add(card);
            if (item.IsWallpaper)
                _wallpapers.AddChild(card.Panel);
            else if (item.Id == PdaCosmetics.MediaPlayerId)
                _apps.AddChild(card.Panel);
            else
                products.AddChild(card.Panel);
        }

        products.AddChild(_wallpaperHeading);
        products.AddChild(_wallpapers);
        products.AddChild(_appsHeading);
        products.AddChild(_apps);
        _scroll.AddChild(products);
        AddChild(_scroll);
        Refresh();
    }

    protected override void EnteredTree()
    {
        base.EnteredTree();
        _store.Changed += Refresh;
        _wallet.BalanceChanged += Refresh;
        _store.Request();
        Refresh();
    }

    protected override void ExitedTree()
    {
        _confirmation?.Close();
        _store.Changed -= Refresh;
        _wallet.BalanceChanged -= Refresh;
        base.ExitedTree();
    }

    protected override void VisibilityChanged(bool visible)
    {
        base.VisibilityChanged(visible);
        if (!visible)
            _confirmation?.Close();
    }

    protected override void Resized()
    {
        base.Resized();
        _header.Orientation = Width < 520 ? LayoutOrientation.Vertical : LayoutOrientation.Horizontal;
        var stacked = Width < 580;
        _studioLayout.Orientation = stacked ? LayoutOrientation.Vertical : LayoutOrientation.Horizontal;
        _studioDetails.SetWidth = stacked ? float.NaN : Math.Min(410, Width * 0.46f);
        UpdateColumns();
    }

    private void ShowCollection(bool collectionOnly)
    {
        if (_collectionOnly == collectionOnly)
            return;

        _collectionOnly = collectionOnly;
        _catalogTab.StyleIdentifier = collectionOnly
            ? MainMenuControl.StyleIdentifierTabButton
            : MainMenuControl.StyleIdentifierTabButtonActive;
        _collectionTab.StyleIdentifier = collectionOnly
            ? MainMenuControl.StyleIdentifierTabButtonActive
            : MainMenuControl.StyleIdentifierTabButton;
        _scroll.VScroll = 0;
        Refresh();
    }

    private void Refresh()
    {
        _meritsBalance.Text = _store.Ready ? Loc.GetString("eclipse-lobby-store-amount", ("amount", Merits)) : "—";
        _shardsBalance.Text = _store.Ready ? Loc.GetString("eclipse-lobby-store-amount", ("amount", Shards)) : "—";
        var status = !_store.Ready ? "pda-os-loading"
            : _store.Pending ? "eclipse-lobby-store-pending"
            : _store.Feedback ?? "eclipse-lobby-store-usage";
        _status.SetMessage(Loc.GetString(status), status switch
        {
            "pda-os-purchased" => Owned,
            "pda-os-purchase-failed" => Color.FromHex("#FFAA94"),
            _ => Muted,
        });

        foreach (var card in _cards)
        {
            var included = card.Item.Merits == 0 && card.Item.Shards == 0;
            var owned = Owns(card.Item);
            card.Panel.Visible = !_collectionOnly || owned;
            card.State.Visible = owned;
            card.State.Text = Loc.GetString(included ? "eclipse-lobby-store-included" : "pda-os-owned");
            card.Prices.Visible = !owned;
            UpdatePrice(card.MeritsButton, card.Item, false);
            UpdatePrice(card.ShardsButton, card.Item, true);
        }

        _wallpaperHeading.Visible = _wallpapers.Children.Any(card => card.Visible);
        _wallpapers.Visible = _wallpaperHeading.Visible;
        _apps.Visible = _appsHeading.Visible = _apps.Children.Any(card => card.Visible);
        UpdateColumns();
    }

    private void UpdateColumns()
    {
        var availableColumns = Width >= 980 ? 4 : Width >= 460 ? 2 : 1;
        var columns = Math.Clamp(_wallpapers.Children.Count(card => card.Visible), 1, availableColumns);
        if (_wallpapers.Columns != columns)
            _wallpapers.Columns = columns;
    }

    private ItemCard BuildCard(PdaCosmetic item)
    {
        var studio = item.Id == "studio";
        var state = new Label
        {
            FontColorOverride = Owned,
            StyleIdentifier = MainMenuControl.StyleIdentifierText,
            ClipText = true,
            MinHeight = 34,
        };
        var merits = PriceButton(item, false);
        var shards = PriceButton(item, true);
        var prices = new BoxContainer { SeparationOverride = 6, Children = { merits, shards } };
        var title = new Label
        {
            Text = ItemName(item),
            StyleIdentifier = studio ? MainMenuControl.StyleIdentifierRoadmapItemTitle : MainMenuControl.StyleIdentifierHeaderGold,
            ClipText = true,
        };
        PanelContainer panel;
        if (studio)
        {
            _studioDetails.AddChild(new Label
            {
                Text = Loc.GetString("eclipse-lobby-store-studio-kind"),
                StyleIdentifier = MainMenuControl.StyleIdentifierGoldSmall,
                ClipText = true,
            });
            _studioDetails.AddChild(title);
            _studioDetails.AddChild(Description("pda-os-studio-description"));
            _studioDetails.AddChild(new Control { VerticalExpand = true });
            _studioDetails.AddChild(state);
            _studioDetails.AddChild(prices);
            _studioLayout.AddChild(_studioDetails);
            _studioLayout.AddChild(StudioPreview());
            panel = Surface(_studioLayout, "#26211C", "#65482F", 16);
        }
        else if (item.Id == PdaCosmetics.MediaPlayerId)
        {
            var details = new BoxContainer
            {
                Orientation = LayoutOrientation.Vertical,
                HorizontalExpand = true,
                SeparationOverride = 5,
                Children = { title, Description("pda-media-store-description"), state, prices },
            };
            prices.MaxWidth = 300;
            prices.HorizontalAlignment = HAlignment.Left;
            merits.MinWidth = shards.MinWidth = 84;
            var contents = new BoxContainer
            {
                SeparationOverride = 14,
                Children = { Icon(PdaDesktopIcon.IconPath(item.Id), 52), details },
            };
            panel = Surface(contents, "#222120", "#3A3733", 12);
        }
        else
        {
            var preview = new PdaWallpaperPreview(item.Id) { MinHeight = 140 };
            var footer = new BoxContainer
            {
                Orientation = LayoutOrientation.Vertical,
                SeparationOverride = 6,
                Margin = new Thickness(10, 4, 10, 10),
                Children = { title, state, prices },
            };
            var contents = new BoxContainer
            {
                Orientation = LayoutOrientation.Vertical,
                SeparationOverride = 4,
                Children = { preview, footer },
            };
            panel = Surface(contents, "#222120", "#3A3733", 5);
        }

        panel.HorizontalExpand = true;
        return new ItemCard(item, panel, state, prices, merits, shards);
    }

    private static PanelContainer StudioPreview()
    {
        var wallpaper = new PanelContainer
        {
            MinHeight = 158,
            RectClipContent = true,
            PanelOverride = new StyleBoxEmpty(),
            Children = { new PdaWallpaperPreview("orbit") },
        };
        var frame = Surface(new PdaWallpaperPreview("sunset") { SetSize = new Vector2(108, 53) }, "#352B21", "#B48B61", 4);
        frame.Margin = new Thickness(12);
        frame.HorizontalAlignment = HAlignment.Right;
        frame.VerticalAlignment = VAlignment.Top;
        wallpaper.AddChild(frame);

        var dock = new BoxContainer { SeparationOverride = 7 };
        foreach (var icon in new[] { "apps", "notes", "appearance" })
            dock.AddChild(Icon($"/Textures/_Eclipse/Interface/PDA/Icons/Field/{icon}.png", 19));
        var dockPanel = Surface(dock, "#242321", "#5C5145", 6);
        dockPanel.Margin = new Thickness(10);
        dockPanel.HorizontalAlignment = HAlignment.Left;
        dockPanel.VerticalAlignment = VAlignment.Bottom;
        wallpaper.AddChild(dockPanel);

        var monitor = Surface(wallpaper, "#141413", "#4D4236", 6);
        monitor.HorizontalExpand = true;
        return monitor;
    }

    private ContainerButton PriceButton(PdaCosmetic item, bool shards)
    {
        var price = shards ? item.Shards : item.Merits;
        var button = new ContainerButton
        {
            StyleIdentifier = MainMenuControl.StyleIdentifierShopPrice,
            MinHeight = 34,
            HorizontalExpand = true,
            Children =
            {
                new BoxContainer
                {
                    Align = AlignMode.Center,
                    SeparationOverride = 5,
                    MouseFilter = MouseFilterMode.Ignore,
                    Children =
                    {
                        Icon(shards ? ShardsIcon : MeritsIcon, 17),
                        new Label { Text = Loc.GetString("eclipse-lobby-store-amount", ("amount", price)) },
                    },
                },
            },
        };
        button.OnPressed += _ => ConfirmPurchase(item, shards);
        return button;
    }

    private void UpdatePrice(ContainerButton button, PdaCosmetic item, bool shards)
    {
        var amount = shards ? item.Shards : item.Merits;
        var affordable = (shards ? Shards : Merits) >= amount;
        button.Disabled = !_store.Ready || _store.Pending || !affordable;
        button.ToolTip = _store.Ready && !affordable
            ? Loc.GetString("eclipse-lobby-store-insufficient", ("price", PriceText(item, shards)))
            : Loc.GetString("eclipse-lobby-store-pay", ("price", PriceText(item, shards)));
    }

    private bool Owns(PdaCosmetic item) =>
        (item.Merits == 0 && item.Shards == 0) || _store.Ready && _store.Profile.Owned.Contains(item.Id);

    private void ConfirmPurchase(PdaCosmetic item, bool shards)
    {
        if (_confirmation != null || !_store.Ready || _store.Pending || Owns(item) ||
            (shards ? Shards < item.Shards : Merits < item.Merits))
            return;

        var root = UserInterfaceManager.ModalRoot;
        var width = Math.Min(360, root.Width);
        var message = new RichTextLabel();
        message.SetMessage(Loc.GetString("eclipse-lobby-store-confirm-text",
            ("item", ItemName(item)), ("price", PriceText(item, shards))));
        var cancel = ActionButton("eclipse-lobby-store-cancel", MainMenuControl.StyleIdentifierSecondary);
        var buy = ActionButton("eclipse-lobby-store-confirm-buy", MainMenuControl.StyleIdentifierPrimary);
        var panel = Surface(new BoxContainer
        {
            Orientation = LayoutOrientation.Vertical,
            SeparationOverride = 12,
            Children =
            {
                Heading("eclipse-lobby-store-confirm-title"),
                message,
                new BoxContainer { Align = AlignMode.End, SeparationOverride = 8, Children = { cancel, buy } },
            },
        }, "#26221F", "#846241", 16);
        panel.SetWidth = width;
        var popup = new Popup { Children = { panel } };
        _confirmation = popup;
        popup.OnPopupHide += () =>
        {
            _confirmation = null;
            popup.Orphan();
        };
        cancel.OnPressed += _ => popup.Close();
        buy.OnPressed += _ =>
        {
            popup.Close();
            _store.Buy(item.Id, shards);
        };
        root.AddChild(popup);
        panel.Measure(new Vector2(width, root.Height));
        var size = new Vector2(width, panel.DesiredSize.Y);
        popup.Open(UIBox2.FromDimensions(Vector2.Max(Vector2.Zero, (root.Size - size) / 2), size));
    }

    private static string PriceText(PdaCosmetic item, bool shards) => shards
        ? Loc.GetString("eclipse-lobby-store-price-shards", ("amount", item.Shards))
        : Loc.GetString("eclipse-lobby-store-price-merits", ("amount", item.Merits));

    private static string ItemName(PdaCosmetic item) => Loc.GetString(item.Id == PdaCosmetics.MediaPlayerId
        ? "pda-os-app-media-player"
        : $"pda-os-wallpaper-{item.Id}");

    private static Button ActionButton(string key, string style) => new()
    {
        Text = Loc.GetString(key),
        StyleIdentifier = style,
        MinHeight = 34,
        MinWidth = 100,
    };

    private static Label Heading(string key) => new()
    {
        Text = Loc.GetString(key),
        StyleIdentifier = MainMenuControl.StyleIdentifierHeaderGold,
        ClipText = true,
    };

    private static RichTextLabel Description(string key)
    {
        var description = new RichTextLabel();
        description.SetMessage(Loc.GetString(key), Muted);
        return description;
    }

    private static PanelContainer WalletCard(string icon, string label, Label amount) => Surface(new BoxContainer
    {
        SeparationOverride = 8,
        Children =
        {
            Icon(icon, 22),
            new BoxContainer
            {
                Orientation = LayoutOrientation.Vertical,
                Children =
                {
                    new Label { Text = Loc.GetString(label), StyleIdentifier = MainMenuControl.StyleIdentifierTinySubtle },
                    amount,
                },
            },
        },
    }, "#20201F", "#413A33", 10);

    private static TextureRect Icon(string path, float size) => new()
    {
        TexturePath = path,
        SetSize = new Vector2(size),
        Stretch = TextureRect.StretchMode.KeepAspectCentered,
        VerticalAlignment = VAlignment.Center,
        MouseFilter = MouseFilterMode.Ignore,
    };

    private static PanelContainer Surface(Control content, string background, string border, int padding)
    {
        var style = new EclipseStyleBoxRounded
        {
            BackgroundColor = Color.ToSrgb(Color.FromHex(background)),
            BorderColor = Color.ToSrgb(Color.FromHex(border)),
            BorderThickness = new Thickness(1),
            Radius = 8,
        };
        style.SetContentMarginOverride(StyleBox.Margin.All, padding);
        return new PanelContainer { PanelOverride = style, Children = { content } };
    }

    private sealed record ItemCard(PdaCosmetic Item, PanelContainer Panel, Label State, BoxContainer Prices,
        ContainerButton MeritsButton, ContainerButton ShardsButton);
}
