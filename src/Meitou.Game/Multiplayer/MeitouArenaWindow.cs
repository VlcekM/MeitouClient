using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Title;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The native arena scoreboard. The board and referee actions share the Hub's modal plate, motion, text input and button skins.
/// </summary>
sealed class MeitouArenaWindow
{
    #region Modal

    /// <summary>
    /// Stable ids for the form fields, independent of the selected tab.
    /// </summary>
    static readonly ulong[] Inputs = [.. Enumerable.Range(0, ArenaForm.Rows).Select(i => KitMotion.Id(0x8B02u, i))];

    /// <summary>
    /// The plate leaves a 996 by 590 logical body after padding.
    /// </summary>
    readonly MeitouServerPlate _plate = new(1024, 704, KitMotion.Id(0x8B00u), KitMotion.Id(0x8B01u));

    /// <summary>
    /// Stop accepting text when permissions change, including during the plate's exit animation.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float width, float height)
    {
        var window = player.ArenaWindow;
        bool open = player.UiVisible && window.IsOpen;
        var board = open ? window.Read() : null;
        if ((!open || window.Form == null) && Inputs.Contains(canvas.Input.EditingId)) canvas.Input.CancelEdit();

        return _plate.Draw(canvas, player, width, height, open, Loc.Tr("Arena"),
            window.Status, window.Close, (area, scale) =>
            {
                if (!open) return;
                if (board == null)
                {
                    canvas.DrawCenteredText(Loc.Tr("Disabled"), area, 15 * scale, canvas.Tokens.GreyedBright);
                    return;
                }

                new Panel(canvas, player, board, area, scale).Draw();
            });
    }

    /// <summary>
    /// Keep a focused referee field ahead of the modal's close gesture.
    /// </summary>
    public bool HandleKey(PlayerInterface player, KitInput input, Key key)
    {
        if (Inputs.Contains(input.EditingId))
        {
            if (key == Key.Escape) input.CancelEdit();
            else if (key == Key.Enter) input.CommitEdit();
            else return false;

            return true;
        }

        if (key != Key.Escape) return false;

        if (player.ArenaWindow.Form != null) player.ArenaWindow.Activate("Back");
        else player.ArenaWindow.Close();
        return true;
    }

    #endregion

    /// <summary>
    /// One frame of the desk. All dimensions below are logical pixels relative to the plate body.
    /// </summary>
    readonly struct Panel(KitCanvas canvas, PlayerInterface player, ArenaBoard board, UiRect body, float s)
    {
        #region Layout

        /// <summary>
        /// Public standings use the space under the two columns when there are no referee tools.
        /// </summary>
        float Bottom => player.Session.MayCheat ? 502 : 590;

        /// <summary>
        /// The summary stays put when paging the list or changing tabs.
        /// </summary>
        internal void Draw()
        {
            Header();
            if (player.ArenaWindow.Form is { } form)
            {
                Editor(form);
                return;
            }

            Tabs();
            Board();
            Actions();
            if (player.Session.MayCheat) Admin();
        }

        /// <summary>
        /// Project a logical rectangle into this frame's plate.
        /// </summary>
        UiRect Box(float x, float y, float w, float h) => new(body.X + x * s, body.Y + y * s, w * s, h * s);

        /// <summary>
        /// Truncate individual fields so player names can never overwrite the score or the opposing seed.
        /// </summary>
        void Text(string value, UiRect r, float px, Vector4 ink, int align = -1)
        {
            var renderer = canvas.Renderer;
            float size = px * s;
            string label = renderer.FitText(value, r.Width, size);
            if (align == 0) canvas.DrawCenteredText(label, r, size, ink);
            else if (align > 0) canvas.DrawRightText(label, r, size, ink);
            else renderer.DrawText(label, r.X, r.Y + (r.Height - renderer.LineHeight(size)) / 2, size, ink);
        }

        /// <summary>
        /// Name and rules, phase, registration meter and winner's purse.
        /// </summary>
        void Header()
        {
            var t = canvas.Tokens;
            canvas.Well(Box(0, 0, 996, 80), t.RadiusInner);
            Text(board.Title, Box(18, 8, 460, 34), 24, t.PaperLight);
            Text(board.Rules(), Box(18, 42, 600, 28), 13, t.GreyedBright);

            var badge = Box(494, 13, 135, 26);
            var accent = board.View.Phase is "running" or "open" ? t.Good : t.BrassLight;
            canvas.Renderer.Rect(badge, accent with { W = 0.11f }, 4 * s, accent with { W = 0.5f }, 1);
            Text(board.Phase, Box(499, 13, 125, 26), 13, accent, 0);

            Text(Loc.Tr("Players"), Box(666, 10, 142, 20), 12, t.BrassLight);
            Text(board.Count, Box(666, 28, 142, 28), 18, t.PaperLight);
            float fraction = (float)board.View.Roster.Length / Math.Max(1, board.View.Capacity);
            canvas.ColourBar(KitMotion.Id(0x8B03u), Box(666, 60, 142, 5), fraction, t.Good);
            Text(Loc.Tr("Prize"), Box(830, 10, 148, 20), 12, t.BrassLight, 1);
            Text(board.Purse, Box(830, 28, 148, 34), 20, t.BrassLight, 1);
        }

        /// <summary>
        /// Fit translated captions to their actual clickable area.
        /// </summary>
        float ButtonSize(string label, UiRect r)
        {
            float width = canvas.Renderer.MeasureText(label.ToUpperInvariant(), 12 * s) + label.Length * 0.6f * s;
            return Math.Min(12, 12 * (r.Width - 10 * s) / Math.Max(1, width));
        }

        /// <summary>
        /// Native tab buttons share the same page selection as the Faithful layout.
        /// </summary>
        void Tabs()
        {
            for (int i = 0; i < board.Tabs.Length; i++)
            {
                var r = Box(i * 111, 92, 106, 36);
                string tab = board.Tabs[i];
                float size = ButtonSize(tab, r);
                bool clicked = board.Tab == i
                    ? canvas.PaperButton(KitMotion.Id(0x8B04u, i), r, tab, fontSize: size)
                    : canvas.ForgedButton(KitMotion.Id(0x8B04u, i), r, tab, fontSize: size);
                if (clicked) player.ArenaWindow.Activate("Page" + i);
            }
        }

        #endregion

        #region Matchups

        /// <summary>
        /// Match and ranking rows share one well. The page controls stay in place as results arrive.
        /// </summary>
        void Board()
        {
            var t = canvas.Tokens;
            canvas.Well(Box(0, 138, 661, Bottom - 138), t.RadiusInner);
            if (board.Guide)
            {
                Guide();
                return;
            }

            int count = Math.Min(ArenaWindow.Rows, board.Total - board.Start);
            if (count == 0)
            {
                Text(board.Empty, Box(0, 138, 661, Bottom - 138), 16, t.GreyedBright, 0);
                return;
            }

            float step = (Bottom - 202) / ArenaWindow.Rows;
            for (int i = 0; i < count; i++) Row(board.Start + i, 148 + step * i, step - 4);
            Pager();
        }

        /// <summary>
        /// Three numbered sections for an empty bracket.
        /// </summary>
        void Guide()
        {
            var t = canvas.Tokens;
            float step = (Bottom - 154) / 3;
            for (int i = 0; i < 3; i++)
            {
                var (title, detail) = ArenaBoard.Mode(i);
                float y = 148 + step * i;
                canvas.Renderer.Rect(Box(10, y, 641, step - 6), t.Brass with { W = 0.07f }, 4 * s, t.WellBorder, 1);
                Text("0" + (i + 1), Box(22, y, 72, step - 6), 29, t.BrassLight, 0);
                Text(title, Box(106, y + step / 2 - 35, 520, 28), 18, t.PaperLight);
                MeitouServerPlate.DrawWrapped(canvas, detail, Box(106, y + step / 2, 520, 44), 14 * s, t.GreyedBright);
            }
        }

        /// <summary>
        /// Opposing seeds frame a pair. Only the called matchup gets a brass rim and tinted fill.
        /// </summary>
        void Row(int index, float y, float h)
        {
            var t = canvas.Tokens;
            bool first = board.Selected(index);
            var (number, left, right, seed) = board.Row(index);
            var fill = t.Brass with { W = first ? 0.21f : 0.065f };
            var rim = first ? t.BrassLight with { W = 0.8f } : t.WellBorder;
            canvas.Renderer.Rect(Box(10, y, 641, h), fill, 4 * s, rim, 1);

            Text(number, Box(14, y, 42, h), 13, t.BrassLight, 0);
            Text(left, Box(62, y, board.Drawn ? 222 : 574, h), 15, t.PaperLight);
            if (!board.Drawn) return;

            Text(board.Versus(index), Box(286, y, 89, h), 12, first ? t.BrassLight : t.GreyedBright, 0);
            Text(right, Box(377, y, 222, h), 15, t.PaperLight, 1);
            Text(seed, Box(605, y, 42, h), 13, t.BrassLight, 0);
        }

        /// <summary>
        /// Page through large draws without losing the live fight.
        /// </summary>
        void Pager()
        {
            float y = Bottom - 43;
            if (board.Total > ArenaWindow.Rows)
            {
                if (canvas.ForgedButton(KitMotion.Id(0x8B05u), Box(10, y, 132, 32), Loc.Tr("Previous"), disabled: board.Start == 0))
                    player.ArenaWindow.Activate("PreviousPage");

                bool last = board.Start + ArenaWindow.Rows >= board.Total;
                if (canvas.ForgedButton(KitMotion.Id(0x8B06u), Box(519, y, 132, 32), Loc.Tr("Next"), disabled: last))
                    player.ArenaWindow.Activate("NextPage");
            }

            Text(board.Page, Box(155, y, 351, 32), 14, canvas.Tokens.BrassLight, 0);
        }

        #endregion

        #region Ring and referee controls

        /// <summary>
        /// Direct pit selection keeps the bracket and the personal assignment visible while watching another fight.
        /// </summary>
        void PitButtons()
        {
            var pits = board.View.Pits;
            float width = 296f / pits.Length;
            for (int i = 0; i < pits.Length; i++)
            {
                var pit = pits[i];
                var rect = Box(690 + i * width, 104, width - 5, 31);
                string name = ArenaBoard.Label(pit.Number);
                string caption = pits.Length <= 3 ? name : pit.Number.ToString();
                ulong id = KitMotion.Id(0x8B10u, pit.Number);
                bool clicked = pit.Number == board.Pit.Number
                    ? canvas.PaperButton(id, rect, caption, tooltip: name)
                    : canvas.ForgedButton(id, rect, caption, tooltip: name);
                if (clicked) player.ArenaWindow.Activate("Pit" + pit.Number);
            }
        }

        /// <summary>
        /// Reserve the top of the right column for an active fight. Pack available actions immediately below.
        /// </summary>
        void Actions()
        {
            var t = canvas.Tokens;
            canvas.Well(Box(675, 92, 321, Bottom - 92), t.RadiusInner);
            PitButtons();
            float y = 142;
            if (board.Called)
            {
                Text(board.Clock, Box(690, y, 291, 32), 19, t.BrassLight, 0);
                Fighter(false, y + 32);
                Fighter(true, y + 87);
                y += 143;
            }

            var projects = player.Viewer.Projects!;
            Text(player.ArenaWindow.Caption(projects), Box(690, y, 291, 20), 13, t.BrassLight);
            y += 26;
            int slot = 0;
            foreach (var (key, label) in board.Choices(projects))
            {
                var r = Box(690, y, 291, 37);
                ulong id = KitMotion.Id(0x8B07u, key);
                bool primary = key is "join" or "ready" || slot == 0 && key == "queue";
                bool clicked = primary
                    ? canvas.PaperButton(id, r, label, fontSize: 14)
                    : canvas.ForgedButton(id, r, label, danger: key is "leave" or "unregister", fontSize: 13);
                if (clicked) player.ArenaWindow.Activate(key);
                slot++;
                y += 43;
            }

            if (board.Rounds > 0 && board.View.Pairs.Length > 0) Rounds();
            var focus = Box(690, Bottom - 48, 124, 36);
            var hub = Box(820, Bottom - 48, 161, 36);
            string labelPit = Loc.Tr("View pit {1}", board.Pit.Number);
            string labelHub = Loc.Tr("Hub contributions");
            if (canvas.ForgedButton(KitMotion.Id(0x8B11u), focus, labelPit, fontSize: ButtonSize(labelPit, focus)))
                player.ArenaWindow.Activate("ViewPit");
            if (canvas.ForgedButton(KitMotion.Id(0x8B0Bu), hub, labelHub, fontSize: ButtonSize(labelHub, hub)))
                player.ArenaWindow.Activate("Hub");
        }

        /// <summary>
        /// One connected node per elimination round, including byes.
        /// </summary>
        void Rounds()
        {
            var t = canvas.Tokens;
            float w = Math.Min(50, 291f / board.Rounds);
            float x = 835.5f - w * board.Rounds / 2;
            float y = Bottom - 89;
            if (board.Rounds > 1)
                canvas.Renderer.Rect(Box(x + w / 2, y + 14, w * (board.Rounds - 1), 2), t.PlateRim);

            for (int i = 1; i <= board.Rounds; i++, x += w)
            {
                bool active = i == board.View.Round;
                var rim = i < board.View.Round ? t.Good
                    : active ? t.BrassLight
                    : t.WellBorder;
                var r = Box(x + w / 2 - 15, y, 30, 30);
                var fill = active ? t.Brass : new Vector4(0.13f, 0.11f, 0.09f, 1);
                canvas.Renderer.Rect(r, fill, 15 * s, rim, 1.4f * s);
                Text(i.ToString(), r, 13, active ? new Vector4(0.1f, 0.08f, 0.05f, 1) : t.PaperLight, 0);
            }
        }

        /// <summary>
        /// Ready checks become separate live health bars when the bell rings.
        /// </summary>
        void Fighter(bool right, float y)
        {
            var t = canvas.Tokens;
            var (name, value, hp) = board.Side(right);
            var colour = !board.Live && hp == 0 ? t.GreyedBright
                : right && board.Live ? t.BrassLight
                : t.Good;
            Text(name, Box(690, y, 186, 30), 16, t.PaperLight);
            Text(value, Box(880, y, 100, 30), 15, colour, 1);
            canvas.ColourBar(KitMotion.Id(0x8B08u, right ? 1 : 0), Box(690, y + 36, 290, 9), hp / 100f, colour);
        }

        /// <summary>
        /// Group only the operations available in this phase. Keep tournament cancellation separate at the far right.
        /// </summary>
        void Admin()
        {
            var t = canvas.Tokens;
            canvas.Well(Box(0, 514, 996, 76), t.RadiusInner);
            string heading = Loc.Tr("Admin");
            if (board.Pit.First > 0) heading += "   /   " + ArenaBoard.Label(board.Pit.Number);
            MeitouServerPlate.DrawLabel(canvas, heading, Box(12, 522, 400, 18), s);
            if (board.View.Phase == "open" && board.View.Roster.Length < 2)
                Text(Loc.Tr("Add at least two fighters to start"), Box(196, 520, 786, 20), 13, t.BrassLight, 1);

            int i = 0;
            foreach (var (key, label) in board.Referee())
            {
                float x = key == "cancel" ? 852 : 12 + i * 140;
                var r = Box(x, 544, key == "create" ? 300 : 132, 34);
                float size = ButtonSize(label, r);
                if (canvas.ForgedButton(KitMotion.Id(0x8B09u, key), r, label, danger: key == "cancel", fontSize: size))
                    player.ArenaWindow.Activate(key);
                i++;
            }
        }

        /// <summary>
        /// Keep the tournament summary visible while editing the settings or choosing a fighter.
        /// </summary>
        void Editor(ArenaForm form)
        {
            var t = canvas.Tokens;
            canvas.Well(Box(0, 94, 996, 496), t.RadiusInner);
            Text(form.Title, Box(70, 116, 856, 38), 22, t.PaperLight);
            for (int i = 0; i < form.Fields.Length; i++) Field(form.Fields[i], i);

            bool invalid = form.Command() == null;
            Text(form.Guidance(invalid), Box(70, 476, 856, 34), 14, t.BrassLight);
            if (canvas.ForgedButton(KitMotion.Id(0x8B0Cu), Box(70, 522, 184, 42), Loc.Tr("Cancel")))
                player.ArenaWindow.Activate("Back");
            if (canvas.PaperButton(KitMotion.Id(0x8B0Au), Box(704, 522, 222, 42), Loc.Tr("Apply"), disabled: invalid))
                player.ArenaWindow.Activate("Submit");
        }

        /// <summary>
        /// Use the kit's switches for short lists and a stepper for named roster slots.
        /// </summary>
        void Field(ArenaField field, int i)
        {
            float y = 172 + i * 60;
            Text(field.Label, Box(70, y, 318, 44), 16, canvas.Tokens.BrassLight);
            var r = Box(396, y, 530, 44);
            if (field.Options is not { } options)
            {
                field.Value = MeitouDialogWidgets.DrawTextInput(canvas, Inputs[i], r, field.Value, "", s, 15);
                return;
            }

            ulong id = KitMotion.Id(0x8B0Du, i);
            if (options.Length is 2 or 3 && options.All(o => o.Length <= 15))
            {
                field.Value = canvas.SegmentedSwitch(id, r, options, field.Index).ToString();
                return;
            }

            string choice = canvas.Renderer.FitText(options[field.Index], r.Width - 76 * s, 11 * s, 0.5f * s);
            int step = canvas.StepperPill(id, r, choice, true, true, null, uppercase: false);
            if (step != 0) field.Step(step);
        }

        #endregion
    }
}
