using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Rendering.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Player;
using Tag = Meitou.Game.Ui.MultiplayerNameTags.Tag;

namespace Meitou.Game.Ui;

/// <summary>
/// The stealth indicators of a sneaking player character (docs/game/perception.md "Spotting a sneaker"): a 3D arrow towards each hostile NPC noticing
/// (yellow) or detecting (red) it, and a tag over its head tinted by its state, the original's name-tag colours (hidden blue, almost seen yellow,
/// seen red).
/// </summary>
sealed class StealthView(PlayerInterface player)
{
    #region Stealth arrows

    /// <summary>
    /// The original's arrow colours (FUN_1408586d0). A noticing watcher's arrow.
    /// </summary>
    static readonly Vector3 ArrowNoticed = new(1, 0xdd / 255f, 0);

    /// <summary>
    /// A detecting watcher's arrow.
    /// </summary>
    static readonly Vector3 ArrowDetected = new(0xdd / 255f, 0, 0);

    /// <summary>
    /// This frame's arrows (reused).
    /// </summary>
    readonly List<MarkerRenderer.Arrow> _arrows = [];

    /// <summary>
    /// Hands the world renderer this frame's stealth arrows (the original's <c>FUN_1408586d0</c>): per watcher of a sneaking player character an
    /// <c>arrow.mesh</c> pointing from it at the looker, its tail 12 up and min(d - 7, 15) out towards the looker (d the 3D distance; negative puts
    /// it on the far side, as in the original).
    /// </summary>
    internal void UpdateStealthArrows()
    {
        if (player.Markers is not { } markers) return;

        _arrows.Clear();
        foreach (var c in player.Session.CurrentSnapshot.Characters)
        {
            if (c.Stealth is null) continue;

            var feet = player.Where(c);
            foreach (var w in c.Watchers)
            {
                var d = w.Position - feet;
                float dist = d.Length();
                if (dist < 1e-3f) continue;

                d /= dist;
                var colour = w.Level == StealthExposure.Detected ? ArrowDetected : ArrowNoticed;
                _arrows.Add(new(feet + new Vector3(0, 12, 0) + d * MathF.Min(dist - 7, 15), d, colour));
            }
        }

        markers.Arrows = _arrows.Count == 0 ? [] : [.. _arrows];
    }

    #endregion

    #region Name tags

    /// <summary>
    /// The current server frame's nameplate layout. Single-player draws at the original anchors.
    /// </summary>
    MultiplayerNameTags? _multiplayer;

    /// <summary>
    /// The original's name-tag fallback colours (NameTagStealthHidden / AlmostSeen / Seen). Hidden.
    /// </summary>
    static readonly Vector4 TagHidden = new(0.25f, 0.521f, 0.745f, 1);

    /// <summary>
    /// Almost seen.
    /// </summary>
    static readonly Vector4 TagAlmostSeen = new(0.745f, 0.721f, 0.25f, 1);

    /// <summary>
    /// Seen.
    /// </summary>
    static readonly Vector4 TagSeen = new(0.745f, 0.25f, 0.29f, 1);

    /// <summary>
    /// The original's name-tag range: 1.2e8 squared (about 10954 units) from the camera.
    /// </summary>
    const float NameTagRangeSquared = 1.2e8f;

    /// <summary>
    /// The name tag panel's share of the screen width in the layout; the name's text box (<c>Stretch</c>) lies between its two icons.
    /// </summary>
    const float NameTagWidth = 0.105729f;

    /// <summary>
    /// The share of the name tag panel the <c>Stealth</c> icon (left) takes.
    /// </summary>
    const float StealthIconShare = 0.187192f;

    /// <summary>
    /// The share of the name tag panel the <c>LightLevel</c> icon (right) takes.
    /// </summary>
    const float LightIconShare = 0.157635f;

    /// <summary>
    /// The name tag's font (the layout's <c>Kenshi_TextboxStandardText_Large</c> skin).
    /// </summary>
    const string NameTagFont = "Kenshi_StandardFont_Large";

    /// <summary>
    /// The font of the line under a name tag that names the other players who select the character (<b>engine</b>, multiplayer).
    /// </summary>
    const string SelectorsFont = "Kenshi_StandardFont_Medium";

    /// <summary>
    /// The colour of that line (<see cref="OtherSelectors.Colour"/>).
    /// </summary>
    const string SelectorsColour = OtherSelectors.Colour;

    /// <summary>
    /// The most of a faction's players another clan's tag names before it only counts the rest (one more is still named).
    /// </summary>
    const int TagPlayers = 3;

    /// <summary>
    /// The colour of the "[disconnected]" line under another player's character whose faction nobody plays now.
    /// </summary>
    const string DisconnectedColour = "0.6 0.6 0.6";

    /// <summary>
    /// Overhead muted voice icon colour when the local player muted that speaker.
    /// </summary>
    static readonly Vector4 LocalMutedColour = new(0.95f, 0.34f, 0.34f, 1f);

    /// <summary>
    /// Overhead muted voice icon colour when a player muted themselves or disabled voice chat.
    /// </summary>
    static readonly Vector4 SelfMutedColour = new(0.82f, 0.84f, 0.86f, 1f);

    /// <summary>
    /// A line under a name tag as a share of the tag's height (<see cref="TagHeight"/>): the smaller font needs less, so the lines sit close.
    /// </summary>
    const float SubtitleShare = 0.62f;

    /// <summary>
    /// Alpha change per second when another clan's overhead tag fades in or out on entering or leaving <see cref="PlayerInterface.PlayerTagRange"/>.
    /// </summary>
    const float RangeFadeRate = 4f;

    /// <summary>
    /// Previous frame's range-fade alpha for other clans' characters, swapped with <see cref="_rangeAlpha"/> each frame so gone characters drop out.
    /// </summary>
    Dictionary<CharacterId, float> _prevRangeAlpha = [];

    /// <summary>
    /// This frame's range-fade alpha for other clans' characters.
    /// </summary>
    Dictionary<CharacterId, float> _rangeAlpha = [];

    /// <summary>
    /// Timestamp of the previous <see cref="AddNameTags"/> call for range-fade stepping; 0 on the first frame.
    /// </summary>
    long _lastTagTick;

    /// <summary>
    /// Ground positions shared by all nearby tag checks in one frame.
    /// </summary>
    readonly List<Vector2> _clanPositions = [];

    /// <summary>
    /// Whether <see cref="_clanPositions"/> holds this frame's positions.
    /// </summary>
    bool _clanPositionsGathered;

    /// <summary>
    /// The measured width of each name tag text, by font, text, screen height and minimum text pixels, so a tag is not measured every frame.
    /// </summary>
    readonly Dictionary<(string Font, string Text, int Height, float Minimum), float> _textWidths = [];

    /// <summary>
    /// The frames of the <c>LightLevel</c> icon in <c>Kenshi_CharacterNameTags</c> (Verified, kenshi_images.xml).
    /// </summary>
    const int LightLevelFrames = 7;

    /// <summary>
    /// Whether the world leaves a character undrawn (above the viewed floor, or inside a closed building): its task bar does not show and it
    /// cannot be picked; its name tag still shows, as in the original (docs/game/perception.md).
    /// </summary>
    public Func<CharacterId, bool>? HiddenInWorld { get; set; }

    /// <summary>
    /// Whether a place is inside a building this client shows from outside, roof on: another clan's character standing there has no tag
    /// (<b>engine</b>, multiplayer).
    /// </summary>
    public Func<Vector3, bool>? InClosedBuilding { get; set; }

    /// <summary>
    /// Where a character's head was last drawn in the world (its <c>Bip01 Head</c>); null when it was not drawn.
    /// </summary>
    public Func<CharacterId, Vector3?>? DrawnHead { get; set; }

    /// <summary>
    /// The name tag over each of the viewer's characters (<see cref="PlayerInterface.IsViewers"/>: in multiplayer not another clan's) within the
    /// original's range: the <c>Kenshi_CharacterNamePanel</c> layout (<b>Verified</b>),
    /// 0.1057 x 0.0296 of the screen, the name centred in <c>Kenshi_StandardFont_Large</c> with a shadow in the middle 0.655, and while the character
    /// sneaks the <c>Stealth</c> icon on the left in the state's tag colour. The name is white and in square brackets when the character is selected,
    /// grey and bare otherwise (<c>NameTagSelected</c> / <c>NameTagUnselected</c>, the brackets from a screenshot of the original; <b>Observed</b>);
    /// while it sneaks, also the <c>LightLevel</c> icon on the right from its light level. The panel stands on the head like a speech bubble does
    /// (<see cref="TagAnchor"/>). A name too long for the layout's box widens the panel (<see cref="PanelWidth"/>). A dead character has
    /// none, as in the original (<b>Observed</b>, docs/game/perception.md). One left undrawn above the viewed floor or in a closed building
    /// keeps its tag (<b>Verified</b>, decompile; docs/game/perception.md). In multiplayer lines stand under the tag, which is lifted by them
    /// (<see cref="Subtitles"/>, <b>engine</b>).
    /// </summary>
    internal void AddNameTags(List<UiControl> controls)
    {
        if (player.PlaysOnServer) (_multiplayer ??= new()).Begin();
        else _multiplayer = null;

        if (player.CharacterEditor.EditorOpen)
        {
            _prevRangeAlpha.Clear();
            _rangeAlpha.Clear();
            _lastTagTick = 0;
            return;
        }

        int onScreenPlayers = GatherTags(controls);
        if (_multiplayer is null) return;

        bool useDots = player.PlayerTagDots < Host.UserConfig.MaxPlayerTagDots && onScreenPlayers > player.PlayerTagDots;

        // Reserve the pointed tag first but paint it last, above even a fixed carrier stack.
        Tag? pointed = null;
        foreach (var tag in _multiplayer.Ordered())
        {
            if (tag.Priority == 0)
            {
                _multiplayer.Reserve(tag, Bounds(tag));
                pointed = tag;
            }
            else PlaceTag(controls, tag, _multiplayer, useDots);
        }

        if (pointed is { } hovered) DrawTag(controls, hovered, 0);
    }

    /// <summary>
    /// Single-player draws each tag immediately. A server frame collects only tags that passed the same visibility checks, returning the number
    /// of visible player characters on screen.
    /// </summary>
    int GatherTags(List<UiControl> controls)
    {
        bool firstFrame = _lastTagTick == 0;
        long now = Stopwatch.GetTimestamp();
        float dt = firstFrame ? 0 : MathF.Min((float)Stopwatch.GetElapsedTime(_lastTagTick, now).TotalSeconds, 0.1f);
        _lastTagTick = now;
        (_prevRangeAlpha, _rangeAlpha) = (_rangeAlpha, _prevRangeAlpha);
        _rangeAlpha.Clear();

        _clanPositions.Clear();
        _clanPositionsGathered = false;
        bool hasModTags = player.HasModNameTags;
        int n = 0;
        int onScreenPlayers = 0;
        foreach (var c in player.Session.CurrentSnapshot.Characters)
        {
            if (c.Body is { Dead: true } || HiddenBySneak(c)) continue;
            if (!hasModTags && (!c.IsPlayer || c.Name.Length == 0)) continue;

            bool own = player.IsViewers(c);
            bool speaking = player.Voice.IsCharacterSpeaking(c.Id);
            bool fadingOut = !own && _prevRangeAlpha.ContainsKey(c.Id);
            if (!hasModTags && !own && !speaking
                && (!player.ShowNames || player.Viewer.Mode != PlayerMode.FreeClans || (player.PlayerTagRange <= 0 && !fadingOut) || !IsDrawn(c.Id)))
                continue;
            if (hasModTags && !own && !speaking && !IsDrawn(c.Id)) continue;

            // FUN_1406e8100: a carried character's position is its carrier's feet (FUN_1405ce680) and its tag is lifted by one text-box height
            // (0x1406e84fa) so it stacks above the carrier's tag (anchored at the carrier's height so incapacitated/animal loads do not drop to waist height).
            bool carried = !c.CarriedBy.IsNone;
            var anchor = carried ? player.Carrier(c) : c;
            var feet = player.Where(anchor);
            if (Vector3.DistanceSquared(player.Eye, feet) >= NameTagRangeSquared) continue;
            if (player.Project(TagAnchor(anchor, feet)) is not { } head) continue;

            float rangeAlpha = StepRangeAlpha(c, feet, own, speaking, firstFrame, dt);
            bool defaultVisible = own
                ? c.IsPlayer && c.Name.Length > 0 && (speaking || player.ShowNames)
                : rangeAlpha > 0f;
            bool visible = ResolveTag(c, anchor, feet, own, defaultVisible, out var over);
            if (!visible)
            {
                if (own && c.Stealth is { } stealth && over?.Visible != false)
                    AddSneakIconsOnly(controls, c, anchor, head, stealth, n++);
                continue;
            }
            if (over?.Caption is null && c.Name.Length == 0) continue;

            if (c.IsPlayer && head.X >= 0 && head.X <= player.Width && head.Y >= 0 && head.Y <= player.Height)
                onScreenPlayers++;

            float alpha = over?.Visible == true && rangeAlpha <= 0f ? 1f : rangeAlpha;
            var tag = PrepareTag(c, anchor, feet, head, own, over, n++, speaking, alpha);
            if (_multiplayer is null) DrawTag(controls, tag, 0);
            else _multiplayer.Add(tag);
        }

        return onScreenPlayers;
    }

    /// <summary>
    /// Steps the range-fade alpha for another clan's character on entering or leaving <see cref="PlayerInterface.PlayerTagRange"/>.
    /// Returns 1 for own characters and speakers, and 0 when hidden or fully faded out.
    /// </summary>
    float StepRangeAlpha(CharacterSnapshot c, Vector3 feet, bool own, bool speaking, bool firstFrame, float dt)
    {
        if (own) return 1f;
        if (!c.IsPlayer || c.Name.Length == 0 || NameHidden(c.Faction)) return 0f;

        bool canShowByRange = player.ShowNames && player.Viewer.Mode == PlayerMode.FreeClans && InClosedBuilding?.Invoke(feet) != true;
        bool inRange = canShowByRange && player.PlayerTagRange > 0 && NearClan(feet);
        if (speaking)
        {
            if (inRange) _rangeAlpha[c.Id] = 1f;
            return 1f;
        }
        if (!canShowByRange) return 0f;

        float prev = _prevRangeAlpha.GetValueOrDefault(c.Id);
        float alpha = inRange
            ? (firstFrame || player.NoAnimations ? 1f : MathF.Min(1f, prev + dt * RangeFadeRate))
            : (player.NoAnimations ? 0f : MathF.Max(0f, prev - dt * RangeFadeRate));

        if (alpha > 0.001f) _rangeAlpha[c.Id] = alpha;
        else alpha = 0f;

        return alpha;
    }

    /// <summary>
    /// Whether <paramref name="c"/>'s overhead name text is shown (with any extension override in <paramref name="over"/>); shared by
    /// <see cref="AddNameTags"/> and <see cref="TagClearance"/> so tags and speech bubbles never drift. Another clan's character has none while
    /// one of its players hides their name (<see cref="NameHidden"/>), as its character name would give them away.
    /// </summary>
    bool ResolveTag(CharacterSnapshot c, Vector3 feet, bool own, out UiNameTagOverride? over)
    {
        bool speaking = player.Voice.IsCharacterSpeaking(c.Id);
        bool defaultVisible = c.IsPlayer && c.Name.Length > 0 && (own || !NameHidden(c.Faction))
            && (speaking || (player.ShowNames && (own || player.Viewer.Mode == PlayerMode.FreeClans && player.PlayerTagRange > 0 && OthersTagShown(feet))));
        return ResolveTag(c, c, feet, own, defaultVisible, out over);
    }

    /// <summary>
    /// Apply camera visibility to other clans' tags, including speakers and fading names, before extensions get their say.
    /// </summary>
    bool ResolveTag(CharacterSnapshot c, CharacterSnapshot anchor, Vector3 feet, bool own, bool defaultVisible, out UiNameTagOverride? over)
    {
        if (defaultVisible && !own && player.PlaysOnServer && player.HideObscuredPlayerTags)
            defaultVisible = !TagObscured(anchor, feet);

        if (!player.HasModNameTags)
        {
            over = null;
            return defaultVisible;
        }

        // The sources start from the name the tag would show, so one that adds to it keeps what the mods' text sources made of it.
        string shown = player.ShownName(c, ShownPlace.Label);
        var ctx = new UiNameTagContext(c, defaultVisible, own, player.ShowNames, defaultVisible, shown, null, null, null);
        over = player.ModNameTag(in ctx);
        return over?.Visible ?? defaultVisible;
    }

    /// <summary>
    /// Check the carrier's head for the whole stack. The text anchor sits above the head and can clear a wall that hides the character.
    /// </summary>
    bool TagObscured(CharacterSnapshot anchor, Vector3 feet)
    {
        if (HiddenInWorld?.Invoke(anchor.Id) == true) return true;

        var target = DrawnHead?.Invoke(anchor.Id) ?? TagAnchor(anchor, feet);
        var offset = target - player.Eye;
        float distance = offset.Length();
        return distance > 0 && player.Obscured((player.Eye, offset / distance), distance, drawn: true, limitToTarget: true);
    }

    /// <summary>
    /// Draws only the centred stealth and light-level icons when Show Names is off and no extension forced the name tag on or hid it.
    /// </summary>
    void AddSneakIconsOnly(List<UiControl> controls, CharacterSnapshot c, CharacterSnapshot anchor, Vector2 head, StealthExposure state, int n)
    {
        float layoutWidth = player.Width * NameTagWidth, height = TagHeight, scale = player.UiScale;
        float icons = layoutWidth * (StealthIconShare + LightIconShare);
        bool carried = !c.CarriedBy.IsNone && !HiddenBySneak(anchor);
        float under = carried ? height : 0;
        float y = head.Y - 4 * scale - height - under;
        float stealthX = head.X - icons / 2;
        AddSneakIconsAt(controls, c, state, n, stealthX, stealthX + layoutWidth * StealthIconShare, y);
    }

    /// <summary>
    /// The stealth icon at <paramref name="stealthX"/> and the light-level icon at <paramref name="lightX"/>, on a tag whose top is
    /// <paramref name="y"/>.
    /// </summary>
    void AddSneakIconsAt(List<UiControl> controls, CharacterSnapshot c, StealthExposure state, int n, float stealthX, float lightX, float y)
    {
        float layoutWidth = player.Width * NameTagWidth, height = TagHeight;
        var stealthBox = new UiRect(stealthX, y + height * 0.09375f, layoutWidth * StealthIconShare, height * 0.84375f);
        var lightBox = new UiRect(lightX, y, layoutWidth * LightIconShare, height);
        AddSneakIcons(controls, c, state, n, stealthBox, lightBox);
    }

    /// <summary>
    /// Collects the text and the height of any carrier's tag before resolving collisions.
    /// </summary>
    Tag PrepareTag(CharacterSnapshot c, CharacterSnapshot anchor, Vector3 feet, Vector2 head, bool own, UiNameTagOverride? over, int n, bool speaking,
        float alpha)
    {
        string name = over?.Caption ?? player.ShownName(c, ShownPlace.Label);
        string caption = c.Selected ? $"[{name}]" : name;
        var lines = Subtitles(c, over);
        float anchorLift = 0;
        if (!c.CarriedBy.IsNone && !HiddenBySneak(anchor))
        {
            bool anchorOwn = player.IsViewers(anchor);
            bool anchorShown = ResolveTag(anchor, feet, anchorOwn, out var anchorOver);
            if (anchorShown) anchorLift = TagHeight + Subtitles(anchor, anchorOver).Count * SubtitleHeight;
            else if (anchorOwn && anchor.Stealth is not null && anchorOver?.Visible != false) anchorLift = TagHeight;
        }

        head.Y -= 4 * player.UiScale;
        int priority = c.Id == player.Session.Pointed ? 0
            : c.Selected ? 1
            : speaking ? 2
            : own ? 3
            : 4;

        return new(c, head, n, priority, own, caption, over, anchorLift, lines, alpha);
    }

    /// <summary>
    /// Keeps carried pairs aligned and preserves explicit mod labels, voice activity and stealth feedback.
    /// </summary>
    void PlaceTag(List<UiControl> controls, Tag tag, MultiplayerNameTags layout, bool useDots)
    {
        var c = tag.Character;
        var full = Bounds(tag);
        if (!c.CarriedBy.IsNone || !c.Carrying.IsNone)
        {
            layout.Reserve(tag, full);
            DrawTag(controls, tag, 0);
            return;
        }

        if (layout.TryPlace(tag, full, TagHeight, 0, out float lift))
        {
            DrawTag(controls, tag, lift);
            return;
        }

        if (!useDots || tag.Override is not null || tag.Own && c.Stealth is not null || player.Voice.IsCharacterSpeaking(c.Id))
        {
            layout.Reserve(tag, full);
            DrawTag(controls, tag, 0);
            return;
        }

        if (tag.Lines.Count > 0)
        {
            tag.Lines.Clear();

            if (!tag.Own && FactionPlayers(c.Faction).Count >= 2 && player.ShownFactionTag(c.Faction) is { Length: > 0 } shortName)
                tag.Lines.Add(($"[{shortName}]", FormatRgb(MultiplayerNameTags.Colour(c.Faction)), null));

            if (layout.TryPlace(tag, Bounds(tag), TagHeight, 3, out lift))
            {
                DrawTag(controls, tag, lift);
                return;
            }
        }

        AddMarker(controls, tag, layout);
    }

    /// <summary>
    /// The text's actual width, including any wider subtitle and the space taken by icons.
    /// </summary>
    UiRect Bounds(Tag tag)
    {
        float layout = player.Width * NameTagWidth;
        float icons = layout * (StealthIconShare + LightIconShare);
        float panel = PanelWidth(tag.Caption, layout, icons);
        float width = TextWidth(NameTagFont, tag.Caption) ?? panel - icons;
        float centre = tag.Head.X + layout * (StealthIconShare - LightIconShare) / 2;
        float left = centre - width / 2, right = centre + width / 2;
        if (tag.Own && tag.Character.Stealth is not null)
        {
            left = tag.Head.X - panel / 2;
            right = tag.Head.X + panel / 2;
        }

        if (player.Voice.IsCharacterVoiceMuted(tag.Character, tag.Own, out _)) right += TagHeight;

        foreach (var line in tag.Lines)
        {
            float half = (SubtitleWidth(line.Text) + (line.SpeakingLevel.HasValue ? SubtitleHeight * 1.2f : 0)) / 2;
            left = MathF.Min(left, tag.Head.X - half);
            right = MathF.Max(right, tag.Head.X + half);
        }

        float height = TagHeight + tag.Lines.Count * SubtitleHeight;
        return new(left, tag.Head.Y - tag.CarrierHeight - height, right - left, height);
    }

    /// <summary>
    /// A small, dark-rimmed faction marker when text cannot fit. Never cover another label with it.
    /// </summary>
    void AddMarker(List<UiControl> controls, Tag tag, MultiplayerNameTags layout)
    {
        float size = MathF.Max(6, MathF.Round(TagHeight * 0.4f));
        var box = new UiRect(MathF.Round(tag.Head.X - size / 2), tag.Head.Y - size, size, size);
        if (!layout.TryPlace(tag, box, size, 6, out float lift)) return;

        box = box with { Y = box.Y - lift };
        var fill = new UiRect(box.X + 1, box.Y + 1, size - 2, size - 2);
        var rim = tag.Character.Selected ? Vector4.One : new Vector4(0, 0, 0, 0.85f);
        var colour = MultiplayerNameTags.Colour(tag.Character.Faction);
        var props = new Dictionary<string, string>();
        ApplyAlpha(props, tag.Alpha);
        controls.Add(new($"nametag-rim-{tag.Number}", "Widget", box, "", "", "", true, props, rim, Pickable: false));
        controls.Add(new($"nametag-marker-{tag.Number}", "Widget", fill, "", "", "", true, props, colour, Pickable: false));
    }

    /// <summary>
    /// Draws the chosen name, subtitle lines and icons together at the final position.
    /// </summary>
    void DrawTag(List<UiControl> controls, Tag tag, float lift)
    {
        var c = tag.Character;
        float layoutWidth = player.Width * NameTagWidth, height = TagHeight;
        float icons = layoutWidth * (StealthIconShare + LightIconShare);
        float width = PanelWidth(tag.Caption, layoutWidth, icons);
        float x = tag.Head.X - width / 2;
        float under = tag.Lines.Count * SubtitleHeight + tag.CarrierHeight;
        float y = tag.Head.Y - lift - height - under;
        var box = new UiRect(x + layoutWidth * StealthIconShare, y, width - icons, height);
        AddNameText(controls, c, tag.Caption, tag.Number, box, tag.Override?.TextColour, tag.Alpha);

        for (int i = 0; i < tag.Lines.Count; i++)
            AddSubtitle(controls, tag.Lines[i], $"{tag.Number}-{i}", tag.Head.X, y + height + i * SubtitleHeight, tag.Alpha);

        if (tag.Own && c.Stealth is { } state)
            AddSneakIconsAt(controls, c, state, tag.Number, x, x + width - layoutWidth * LightIconShare, y);

        if (player.Voice.IsCharacterVoiceMuted(c, tag.Own, out bool locallyMuted))
            AddMutedIcon(controls, tag.Caption, tag.Number, x, y, width, height, icons, layoutWidth, locallyMuted, tag.Alpha);
    }

    /// <summary>
    /// Draws a muted speaker icon immediately to the right of another player's overhead name.
    /// </summary>
    void AddMutedIcon(List<UiControl> controls, string caption, int n, float x, float y, float width, float height, float icons,
        float layoutWidth, bool locallyMuted, float alpha)
    {
        float iconSize = MathF.Round(height * 0.68f);
        float iconGap = MathF.Max(3f, MathF.Round(height * 0.14f));
        float textLeft = x + layoutWidth * StealthIconShare;
        float textBoxWidth = width - icons;
        float captionWidth = MathF.Min(textBoxWidth, TextWidth(NameTagFont, caption) ?? textBoxWidth);
        float textRight = textLeft + (textBoxWidth + captionWidth) * 0.5f;
        float iconX = textRight + iconGap;
        float iconY = y + (height - iconSize) * 0.5f;
        var tint = locallyMuted ? LocalMutedColour : SelfMutedColour;
        var props = new Dictionary<string, string>
        {
            [UiPainter.SpeakerLevel] = "0",
            [UiPainter.SpeakerMuted] = "true",
        };
        ApplyAlpha(props, alpha);

        // 1px dark shadow keeps the vector icon readable against bright terrain, matching the name text shadow.
        controls.Add(new($"nametag-muted-shadow-{n}", UiPainter.SpeakerIconType, new UiRect(iconX + 1f, iconY + 1f, iconSize, iconSize),
            "", "", "", true, props, new Vector4(0f, 0f, 0f, 0.65f), Pickable: false));
        controls.Add(new($"nametag-muted-{n}", UiPainter.SpeakerIconType, new UiRect(iconX, iconY, iconSize, iconSize),
            "", "", "", true, props, tint, Pickable: false));
    }

    /// <summary>
    /// One row of a character's overhead name panel.
    /// </summary>
    float TagHeight => player.Height * 0.0296296f;

    /// <summary>
    /// One line under a name tag (<see cref="Subtitles"/>).
    /// </summary>
    float SubtitleHeight => TagHeight * SubtitleShare;

    /// <summary>
    /// StealthMasks omits unseen enemies and strips the meter for the clan that spotted them. The Sneak order stays set in both cases.
    /// An ally's visible meter describes detection by others and cannot reveal the ally's tag.
    /// </summary>
    bool HiddenBySneak(CharacterSnapshot c) =>
        c.Stealth is not null && !player.IsViewers(c);

    /// <summary>
    /// Space above a speaking character occupied by its name and any faction or selection subtitle.
    /// </summary>
    internal float TagClearance(CharacterSnapshot c)
    {
        if (!player.UiVisible || c.Body is { Dead: true } || HiddenBySneak(c)) return 0;

        if (_multiplayer is not null) return _multiplayer.Clearance(c.Id);

        bool own = player.IsViewers(c);
        if (player.HasModNameTags && !own && !IsDrawn(c.Id)) return 0;

        bool visible = ResolveTag(c, player.Where(player.Carrier(c)), own, out var over);
        if (!visible || over?.Caption is null && c.Name.Length == 0) return 0;

        return TagHeight + Subtitles(c, over).Count * SubtitleHeight;
    }

    /// <summary>
    /// Whether another clan's character standing at <paramref name="feet"/> shows its tag: near the viewer's clan (<see cref="NearClan"/>) and not
    /// under the roof of a building shown from outside (<see cref="InClosedBuilding"/>).
    /// </summary>
    bool OthersTagShown(Vector3 feet) => NearClan(feet) && InClosedBuilding?.Invoke(feet) != true;

    /// <summary>
    /// The viewer's living characters anchor nearby names even when the camera moves independently.
    /// </summary>
    void GatherClanPositions()
    {
        _clanPositionsGathered = true;
        foreach (var member in player.Session.CurrentSnapshot.Characters)
        {
            if (!player.IsViewers(member) || member.Body is { Dead: true }) continue;

            var feet = player.Where(player.Carrier(member));
            _clanPositions.Add(new Vector2(feet.X, feet.Z));
        }
    }

    /// <summary>
    /// Within <see cref="PlayerInterface.PlayerTagRange"/> of at least one of the viewer's characters, measured on the ground.
    /// </summary>
    bool NearClan(Vector3 feet)
    {
        float range = player.PlayerTagRange;
        if (range <= 0) return false;
        if (!_clanPositionsGathered) GatherClanPositions();

        float limit = range * range;
        var at = new Vector2(feet.X, feet.Z);
        foreach (var position in _clanPositions)
        {
            if (Vector2.DistanceSquared(at, position) <= limit) return true;
        }

        return false;
    }

    /// <summary>
    /// The full subtitle lines before placement. Own characters list other selectors, other clans list players and the faction tag: the first
    /// <see cref="TagPlayers"/> of them and how many more there are, all of them on hover. Hovering adds the disconnected status when no player
    /// of that clan is connected (docs/simulation.md "Logging off").
    /// </summary>
    List<(string Text, string Colour, float? SpeakingLevel)> Subtitles(CharacterSnapshot c, UiNameTagOverride? over = null)
    {
        var lines = new List<(string Text, string Colour, float? SpeakingLevel)>(2);
        if (over?.Subtitle is { } modSub)
        {
            string colour = over.Value.SubtitleColour is { } sc ? FormatRgb(sc) : "0.86 0.82 0.71";
            lines.Add((modSub, colour, null));
        }
        if (player.Voice.IsCharacterSpeaking(c.Id))
            lines.Add((Loc.Tr("Speaking"), "0.45 0.95 0.55", player.Voice.CharacterSpeakingLevel(c.Id)));
        if (!player.ShowNames || !c.IsPlayer) return lines;

        if (player.IsViewers(c))
        {
            if (OtherSelectors.Of(player, [c.Id]) is { } selectors) lines.Add((selectors, SelectorsColour, null));
            return lines;
        }

        // Multi-player factions lead with their 3-letter faction tag; a lone player shows only their name.
        bool pointed = c.Id == player.Session.Pointed;
        var (names, count, connected) = FactionPlayers(c.Faction, pointed ? int.MaxValue : TagPlayers);
        if (count >= 1)
        {
            string colour = _multiplayer is null ? SelectorsColour : FormatRgb(MultiplayerNameTags.Colour(c.Faction));
            string tag = count >= 2 ? player.ShownFactionTag(c.Faction) : "";
            if (tag.Length > 0) lines.Add((Loc.Tr("[{1}] {2}", tag, names), colour, null));
            else lines.Add((names, colour, null));
        }
        if (!connected && pointed) lines.Add(("[" + Loc.Tr("disconnected") + "]", DisconnectedColour, null));

        return lines;
    }

    /// <summary>
    /// The names of the players who play <paramref name="faction"/> (<see cref="WorldSnapshot.Players"/>, the server's seat left out), joined by
    /// commas, how many there are, and whether any of them is connected. More than <paramref name="most"/> end in how many are left out ("+7").
    /// </summary>
    internal (string Names, int Count, bool Connected) FactionPlayers(int faction, int most = int.MaxValue)
    {
        List<string>? names = null;
        bool connected = false;
        foreach (var seat in player.Session.CurrentSnapshot.Players)
        {
            if (seat.Seat == 0 || seat.Faction != faction) continue;

            connected |= !seat.Away;
            if (seat.HideName) continue;

            names ??= [];
            names.Add(seat.Name);
        }

        if (names is null) return ("", 0, connected);

        // A "+1" would take the place of the one name it leaves out.
        string joined = names.Count - most <= 1 ? string.Join(", ", names) : $"{string.Join(", ", names.Take(most))} +{names.Count - most}";
        return (joined, names.Count, connected);
    }

    /// <summary>
    /// Whether a player of <paramref name="faction"/> hides their name (the admin cheat <see cref="Simulation.Factions.SeatListing.HideName"/>).
    /// </summary>
    bool NameHidden(int faction)
    {
        foreach (var seat in player.Session.CurrentSnapshot.Players)
        {
            if (seat.Seat != 0 && seat.Faction == faction && seat.HideName) return true;
        }

        return false;
    }

    /// <summary>
    /// The name tag panel's width for <paramref name="caption"/>: the layout's, or wider by as much as the name and its one-pixel shadow need to
    /// show whole (the original shows a long name such as "[Drifter-cannibal escapee]" in full, <b>Observed</b>; whether it widens the panel or
    /// lets the text overflow its box is <b>Unknown</b>). The text box stretches with the panel and the icons keep their size at its edges, by
    /// the layout's <c>Stretch</c>, <c>Left</c> and <c>Right</c> aligns.
    /// </summary>
    float PanelWidth(string caption, float layoutWidth, float icons)
    {
        if (TextWidth(NameTagFont, caption) is not { } text) return layoutWidth;

        return MathF.Max(layoutWidth, MathF.Ceiling(text) + 1 + icons);
    }

    /// <summary>
    /// The width <paramref name="text"/> takes in <paramref name="font"/> (kept, <see cref="_textWidths"/>); null where text cannot be measured.
    /// </summary>
    float? TextWidth(string font, string text)
    {
        if (!player.CanMeasureUiText) return null;

        var key = (font, text, player.Height, player.StandardPixels);
        if (!_textWidths.TryGetValue(key, out float width))
            _textWidths[key] = width = player.MeasureUiText(font, text, 0, player.StandardPixels)!.Value.Width;

        return width;
    }

    /// <summary>
    /// The text box shared by subtitle measurement and drawing.
    /// </summary>
    float SubtitleWidth(string text) => MathF.Ceiling(TextWidth(SelectorsFont, text) ?? player.Width * NameTagWidth) + 1;

    /// <summary>
    /// One line under a character's tag (<see cref="Subtitles"/>), centred on <paramref name="centreX"/>, as wide as its text needs (<b>engine</b>,
    /// multiplayer).
    /// </summary>
    void AddSubtitle(List<UiControl> controls, (string Text, string Colour, float? SpeakingLevel) line, string key, float centreX, float top,
        float alpha)
    {
        float width = SubtitleWidth(line.Text);
        var style = new Dictionary<string, string>
        {
            ["FontName"] = SelectorsFont,
            ["TextAlign"] = "Center",
            ["TextShadow"] = "true",
            ["TextColour"] = line.Colour,
        };
        ApplyAlpha(style, alpha);

        if (line.SpeakingLevel is { } level)
        {
            float iconSize = MathF.Round(SubtitleHeight * 0.85f);
            float iconGap = MathF.Max(2f, MathF.Round(SubtitleHeight * 0.22f));
            float left = centreX - (iconSize + iconGap + width) * 0.5f;
            var iconBox = new UiRect(left, top + (SubtitleHeight - iconSize) * 0.5f, iconSize, iconSize);
            var iconProps = new Dictionary<string, string> { [UiPainter.SpeakerLevel] = level.ToString("0.###", CultureInfo.InvariantCulture) };
            ApplyAlpha(iconProps, alpha);
            controls.Add(new($"nametag-voice-{key}", UiPainter.SpeakerIconType, iconBox, "", "", "", true, iconProps,
                new Vector4(0.45f, 0.95f, 0.55f, 1f), Pickable: false));
            controls.Add(new($"nametag-sub-{key}", "TextBox", new UiRect(left + iconSize + iconGap, top, width, SubtitleHeight),
                line.Text, "", "", true, style, Vector4.Zero, Pickable: false));
            return;
        }

        var box = new UiRect(centreX - width / 2, top, width, SubtitleHeight);
        controls.Add(new($"nametag-sub-{key}", "TextBox", box, line.Text, "", "", true, style, Vector4.Zero, Pickable: false));
    }

    /// <summary>
    /// Sets <c>Alpha</c> on <paramref name="properties"/> when <paramref name="alpha"/> is below 1.
    /// </summary>
    static void ApplyAlpha(Dictionary<string, string> properties, float alpha)
    {
        if (alpha < 1f) properties["Alpha"] = Math.Clamp(alpha, 0f, 1f).ToString("0.###", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// A colour's red, green and blue, each clamped to 0..1, as the text box style's "r g b".
    /// </summary>
    static string FormatRgb(Vector4 c) =>
        FormattableString.Invariant($"{Math.Clamp(c.X, 0, 1)} {Math.Clamp(c.Y, 0, 1)} {Math.Clamp(c.Z, 0, 1)}");

    /// <summary>
    /// The name of a player character (<paramref name="caption"/>: in square brackets while selected) in its name tag's text box.
    /// </summary>
    void AddNameText(List<UiControl> controls, CharacterSnapshot c, string caption, int n, UiRect box, Vector4? textColour = null, float alpha = 1f)
    {
        string colour = textColour is { } tc ? FormatRgb(tc) : c.Selected ? "1 1 1" : "0.702 0.702 0.702";
        var style = new Dictionary<string, string>
        {
            ["FontName"] = NameTagFont,
            ["TextAlign"] = "Center",
            ["TextShadow"] = "true",
            ["TextColour"] = colour,
        };
        ApplyAlpha(style, alpha);
        controls.Add(new($"nametag-{n}", "TextBox", box, caption, "", "", true, style, Vector4.Zero, Pickable: false));
    }

    /// <summary>
    /// The sneaking character's <c>Stealth</c> icon in its state's colour, in <paramref name="stealthBox"/>, and its <c>LightLevel</c> icon, in
    /// <paramref name="lightBox"/>.
    /// </summary>
    void AddSneakIcons(List<UiControl> controls, CharacterSnapshot c, StealthExposure state, int n, UiRect stealthBox, UiRect lightBox)
    {
        var tint = state switch { StealthExposure.Detected => TagSeen, StealthExposure.Noticed => TagAlmostSeen, _ => TagHidden };
        controls.Add(new($"nametag-stealth-{n}", "ImageBox", stealthBox, "", "", "", true,
            new Dictionary<string, string>
            {
                ["ImageResource"] = "Kenshi_CharacterNameTags",
                ["ImageGroup"] = "Stealth",
                ["ImageName"] = "Stealth",
                ["Colour"] = FormattableString.Invariant($"{tint.X} {tint.Y} {tint.Z} 1"),
            }, default, Pickable: false));

        // The LightLevel icon on the right in the layout's colour: frame round((1 - light) x 6) of its 7, the sun at full light (FUN_1406e8100).
        int frame = (int)MathF.Round((1 - Math.Clamp(c.Light, 0, 1)) * (LightLevelFrames - 1));
        controls.Add(new($"nametag-light-{n}", "ImageBox", lightBox, "", "", "", true,
            new Dictionary<string, string>
            {
                ["ImageResource"] = "Kenshi_CharacterNameTags",
                ["ImageGroup"] = "LightLevel",
                ["ImageName"] = "LightLevel",
                ["ImageFrame"] = frame.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Colour"] = "0.94152 0.805549 0.34137 1",
            }, default, Pickable: false));
    }

    /// <summary>
    /// The point a name tag or speech bubble stands on: the original's fixed height over the feet (<see cref="CharacterSnapshot.TagHeight"/>,
    /// from the race's hull, not a bone, so it does not bob with the run), or just over the drawn head of one in a bed, whose body its clip lays
    /// from the bed's use node onto the mattress.
    /// </summary>
    internal Vector3 TagAnchor(CharacterSnapshot c, Vector3 feet)
    {
        var standing = feet + new Vector3(0, c.TagHeight, 0);
        if (!c.InBed || DrawnHead?.Invoke(c.Id) is not { } head) return standing;

        return head + new Vector3(0, 4, 0);
    }

    #endregion

    #region Task bars

    /// <summary>
    /// The progress bar layout (<c>Kenshi_ProgressBarPanel</c>); null before the UI is read.
    /// </summary>
    internal MyGuiLayout? TaskBarLayout;

    /// <summary>
    /// The fill template's track skin, read once.
    /// </summary>
    string? _taskBarTrack;

    /// <summary>
    /// The floating progress bar over a player character at work, or a code mod's over any character (<c>FloatingProgressBar::ProgressBarWidget</c>,
    /// the <c>Kenshi_ProgressBarPanel</c> layout, <b>Verified</b>): the bar's fill and the centred caption of <see cref="CharacterSnapshot.Bar"/>. Its
    /// top edge is at the character's feet on screen, centred on them (<b>Verified</b>, docs/game/ui-screens.md "Task bars"). Another character's bar
    /// shows only while that character is drawn.
    /// </summary>
    internal void AddTaskBars(List<UiControl> controls)
    {
        if (TaskBarLayout is not { Roots: [var root, ..] } || player.CharacterEditor.EditorOpen) return;

        int n = 0;
        var all = player.Session.CurrentSnapshot.Characters;
        for (int i = 0; i < all.Count; i++)
        {
            var c = all[i];
            if (c.Bar is not { } bar || c.CarriedBy != CharacterId.None) continue;
            bool own = player.IsViewers(c);
            if (!own && !IsDrawn(c.Id)) continue;

            var feet = player.Where(c);
            if (own && ShutAway(c, feet)) continue;
            if (Vector3.DistanceSquared(player.Eye, feet) >= NameTagRangeSquared) continue;
            if (player.Project(feet) is not { } ground) continue;

            float x = ground.X / player.Width - root.Position.Width / 2;
            float y = ground.Y / player.Height;
            AddTaskBar(controls, TaskBarLayout, root, root.Position with { X = x, Y = y }, bar, $"taskbar-{n++}-");
        }
    }

    /// <summary>
    /// Whether one of the viewer's own characters at <paramref name="feet"/> is hidden in a building a mod keeps it from opening
    /// (<see cref="UiRegistration.AddInteriorOpenerFilter"/>): its bar would stand over the closed roof, and a selection box over the roof does not
    /// take it.
    /// </summary>
    internal bool ShutAway(CharacterSnapshot c, Vector3 feet) =>
        player.HasModInteriorOpeners && HiddenInWorld?.Invoke(c.Id) == true && InClosedBuilding?.Invoke(feet) == true;

    /// <summary>
    /// Whether another character's bar may show: it is not hidden indoors or above the viewed floor, and is drawn (within the NPC view range).
    /// </summary>
    internal bool IsDrawn(CharacterId id)
    {
        if (HiddenInWorld?.Invoke(id) == true) return false;

        return DrawnHead is not { } drawn || drawn(id) is not null;
    }

    /// <summary>
    /// One character's bar at <paramref name="at"/>: the layout's controls renamed with <paramref name="prefix"/>, not pickable, and its fill.
    /// </summary>
    void AddTaskBar(List<UiControl> controls, MyGuiLayout layout, MyGuiWidget root, UiRect at, TaskBar bar, string prefix)
    {
        var b = new UiBindings();
        b.RelativePositions[root] = at;
        b.Text["Text"] = bar.Text;
        var arranged = MyGuiPresentation.Arrange(layout, player.Width, player.Height, b, player.UiResources.Layers);
        var parts = new List<UiControl>(arranged.Count + 1);
        foreach (var u in arranged) parts.Add(u with { Name = u.Name.Length > 0 ? prefix + u.Name : u.Name, Pickable = false });

        // The fill is the skin's TrackSkin from the start of TrackPlace (MyGUI ProgressBar, as ResourceLoadBar draws it), under the frame that
        // follows it.
        int place = parts.FindIndex(u => u.Properties.GetValueOrDefault("TemplateOwner") == "ProgressBar"
            && u.Properties.GetValueOrDefault("TemplatePart") == "TrackPlace");
        if (place >= 0 && TaskBarTrack() is { } track)
        {
            var bounds = parts[place].Bounds;
            var fill = bounds with { Width = MathF.Round(bounds.Width * Math.Clamp(bar.Progress, 0, 1)) };
            parts.Insert(place + 1, new UiControl(prefix + "track", "Widget", fill, "", "", track, true,
                new Dictionary<string, string>(), Vector4.Zero, Pickable: false));
        }

        controls.AddRange(parts);
    }

    /// <summary>
    /// The track skin of <c>Kenshi_ProgressBarFill</c>'s root, read once; null when the template is missing.
    /// </summary>
    string? TaskBarTrack()
    {
        if (_taskBarTrack is not null) return _taskBarTrack;
        if (!player.UiResources.Templates.TryGetValue("Kenshi_ProgressBarFill", out var template)) return null;

        _taskBarTrack = MyGuiReader.ReadResourceLayout(template).Roots.FirstOrDefault()?.UserStrings.GetValueOrDefault("TrackSkin");
        return _taskBarTrack;
    }

    #endregion
}
