using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using STS2Mobile.Android;
using STS2Mobile.Patches;

namespace MegaCrit.Sts2.Core.Localization
{
    public sealed class LocManager
    {
        public static LocManager Instance { get; } = new();
        public string Language { get; set; } = "eng";
    }
}

namespace MegaCrit.Sts2.Core.Nodes.Cards.Holders
{
    public partial class NGridCardHolder : Control { }
}

namespace MegaCrit.Sts2.Core.Nodes.Cards
{
    public partial class NCardGrid : Control { }

    public partial class NCard
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override void _EnterTree() { }
    }
}

public partial class Main
{
    private async Task CheckPowerCardFaces(Harmony harmony, NGame game)
    {
        const string atlases = "res://images/atlases/";
        const string framePath = atlases + "ui_atlas.sprites/card/card_frame_attack_s.tres";
        const string artPath = atlases + "card_atlas.sprites/ironclad/strike_ironclad.tres";
        bool enabled = AndroidSettingsBridge.Enabled;
        AndroidSettingsBridge.Enabled = false;
        ShaderCompatibilityPatches.RefreshSettings();
        var view = new SubViewport { Size = new Vector2I(360, 480), GuiSnapControlsToPixels = false,
            Disable3D = true, World2D = new World2D(), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        game.AddChild(view);
        view.AddChild(new ColorRect { Size = view.Size, Color = new Color(0.2f, 0.15f, 0.48f) });
        var holder = new NGridCardHolder { SceneFilePath = "res://scenes/cards/holders/grid_card_holder.tscn",
            Scale = Vector2.One * 0.8f, Position = new Vector2(180.25f, 240.125f) };
        var card = new NCard { SceneFilePath = "res://scenes/cards/card.tscn" };
        holder.AddChild(card);
        var body = Add(card, new Control { Name = "CardContainer" });
        var glow = Add(body, new ColorRect { Name = "Highlight", Position = new Vector2(-162, -180), Size = new Vector2(330, 370), Color = Colors.Purple });
        var group = Add(body, new CanvasGroup { Name = "PortraitCanvasGroup", FitMargin = 1, ClearMargin = 1 });
        var portrait = Add(group, new TextureRect { Name = "Portrait", Position = new Vector2(-125, -168), Size = new Vector2(250, 190),
            ExpandMode = TextureRect.ExpandModeEnum.FitWidth, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered });
        Add(group, new TextureRect { Name = "AncientPortrait", Visible = false });
        foreach (string name in new[] { "AncientBorder", "AncientTextBg", "Lock" }) Add(body, new TextureRect { Name = name, Visible = false });
        var frame = Add(body, new TextureRect { Name = "Frame", Position = new Vector2(-150, -211), Size = new Vector2(300, 422),
            ExpandMode = TextureRect.ExpandModeEnum.FitHeight, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered });
        var label = Add(body, new Label { Name = "DescriptionLabel", Position = new Vector2(-70, 65), Text = "Base 2" });
        var cost = Add(body, new ColorRect { Name = "EnergyIcon", Position = new Vector2(-128, -188), Size = Vector2.One * 48, Color = Colors.Gold });
        using var shader = new Shader();
        using var material = new ShaderMaterial();
        using var art = new AtlasTexture();
        using var rim = new AtlasTexture();
        using var pixels = Image.CreateEmpty(250, 190, false, Image.Format.Rgba8);
        pixels.Fill(Colors.Lime);
        using var image = ImageTexture.CreateFromImage(pixels);
        using var frameImage = Image.CreateEmpty(598, 844, false, Image.Format.Rgba8);
        frameImage.Fill(new Color(0.95f, 0.65f, 0.1f, 0.75f));
        frameImage.FillRect(new Rect2I(60, 96, 478, 355), Colors.Transparent);
        using var frameSheet = ImageTexture.CreateFromImage(frameImage);
        try
        {
            // Use the same prefix as production on the synthetic managed type.
            // The real scene digests, atlas regions and frame shader come from the PCK.
            if (HasPowerPack)
            {
                Require(PowerCardFaces.KnownScenes(), "Unrecognized original grid/card scenes.");
                if (ExpectPowerSaving)
                    ShaderCompatibilityPatches.HookArt(harmony, "Nodes.Cards.NCard", "_EnterTree", typeof(PowerCardFaces), "Enter", false, false);
                portrait.Texture = ResourceLoader.Load<AtlasTexture>(artPath);
                frame.Texture = ResourceLoader.Load<AtlasTexture>(framePath);
                shader.Code = Godot.FileAccess.GetFileAsString("res://shaders/hsv.gdshader");
                shader.TakeOverPath("res://shaders/hsv.gdshader");
            }
            else
            {
                using var reader = new StreamReader(typeof(Main).Assembly.GetManifestResourceStream("hsv_compat"));
                shader.Code = reader.ReadToEnd();
                shader.TakeOverPath("res://shaders/mobile_compat/hsv_compat.gdshader");
                image.TakeOverPath(atlases + "card_atlas_0.png");
                frameSheet.TakeOverPath(atlases + "ui_atlas.png");
                art.Atlas = image;
                art.Region = new Rect2(Vector2.Zero, image.GetSize());
                art.TakeOverPath(artPath);
                rim.Atlas = frameSheet;
                rim.Region = new Rect2(Vector2.Zero, frameSheet.GetSize());
                rim.TakeOverPath(framePath);
                portrait.Texture = art;
                frame.Texture = rim;
            }
            material.Shader = shader;
            material.SetShaderParameter("h", 0.025f);
            material.SetShaderParameter("s", 0.85f);
            material.SetShaderParameter("v", 1f);
            frame.Material = material;
            ModManager.Modded = true;
            Attach();
            await Settle();
            int live = Objects();
            using var original = view.GetTexture().GetImage();
            Require(PowerCardFaces.Targets == 0 && live >= 6 && portrait.Texture != null && frame.Texture != null,
                "Modded card must keep all original layers.");
            view.RemoveChild(holder);
            ModManager.Modded = false;
            Attach();
            await Settle();
            int steady = Objects();
            Require(ExpectPowerSaving ? PowerCardFaces.Targets == 1 && steady < live : PowerCardFaces.Targets == 0 && steady == live,
                $"Grid did not replace the frame and portrait together: live={live}, cached={steady}, targets={PowerCardFaces.Targets}.");
            Compare(original);
            glow.Color = Colors.Yellow;
            label.Text = "Upgraded 5+";
            cost.Color = Colors.Cyan;
            await RenderWarmupFrame();
            using (var changed = view.GetTexture().GetImage())
            {
                var textBounds = new Rect2I(125, 290, 80, 28);
                using var after = changed.GetRegion(textBounds);
                using var before = original.GetRegion(textBounds);
                Require(changed.GetPixel(97, 108).IsEqualApprox(Colors.Cyan) && changed.GetPixel(53, 240).IsEqualApprox(Colors.Yellow) &&
                    !after.GetData().AsSpan().SequenceEqual(before.GetData()),
                    "Cost, highlight and text must remain live in front of and behind the cached face.");
            }
            Require(PowerCardFaces.Targets == (ExpectPowerSaving ? 1 : 0) && group.Visible && frame.Visible && frame.Material == material &&
                group.GetParent() == body && body.GetChildCount() == 8, "Caching changed the card tree, material or visual controls.");

            material.SetShaderParameter("v", 0.25f);
            await CheckChange("frame tint");
            holder.Scale = Vector2.One;
            await Settle();
            Require(PowerCardFaces.Targets == 0 && Objects() >= live, "Enlarged hover must draw the original card.");
            holder.Scale = Vector2.One * 0.8f;
            await CheckChange("hover exit");
            if (HasPowerPack) portrait.Texture = ResourceLoader.Load<AtlasTexture>(atlases + "card_atlas.sprites/ironclad/defend_ironclad.tres");
            else
            {
                pixels.Fill(Colors.Magenta);
                image.Update(pixels);
            }
            await CheckChange("new card or in-place atlas upload");
            view.CanvasTransform = Transform2D.Identity.Scaled(new Vector2(0.87f, 0.87f));
            await CheckChange("display scaling");
            holder.Hide();
            Require(PowerCardFaces.Targets == 0, "Hidden grid retained its render target.");
            holder.Show();
            await CheckChange("grid shown");
            string source = shader.Code;
            shader.Code = "shader_type canvas_item; void fragment(){ COLOR = vec4(1.,0.,0.,1.); }";
            await Settle();
            using (var changed = view.GetTexture().GetImage())
                Require(PowerCardFaces.Targets == 0 && changed.GetPixel(152, 210).IsEqualApprox(Colors.Red), "Edited shader at stock path reused the old frame.");
            shader.Code = source;
            await CheckChange("program restored");
            group.Material = material;
            await Settle();
            Require(PowerCardFaces.Targets == 0, "Custom, masked and blurred groups must draw live.");
            group.Material = null;
            await CheckChange("unmasked");
            holder.Modulate = new Color(1, 1, 1, 0.5f);
            await RenderWarmupFrame();
            Require(PowerCardFaces.Targets == 0 && Objects() >= live,
                "Grid fades must blend the portrait and frame independently.");
            holder.Modulate = Colors.White;
            await CheckChange("fade end");
            group.AddChild(new ColorRect { Color = Colors.Plum, Size = Vector2.One * 20 });
            Require(PowerCardFaces.Targets == 0, "Additional group child was hidden by the cache.");
            group.GetChild(2).Free();
            view.RemoveChild(holder);
            var scroll = new Control { Size = view.Size, ClipChildren = CanvasItem.ClipChildrenMode.Only };
            view.AddChild(scroll);
            Attach(scroll);
            await CheckChange("pooled re-entry into clipped grid");
            scroll.RemoveChild(holder);
            Require(PowerCardFaces.Targets == 0 && frame.Visible && group.Visible, "Card exit did not release its cache.");
            view.RemoveChild(scroll);
            var grid = new NCardGrid { Size = view.Size, SceneFilePath = "res://scenes/cards/card_grid.tscn" };
            view.AddChild(grid);
            scroll.Name = "ScrollContainer";
            grid.AddChild(scroll);
            scroll.Owner = grid;
            Attach(scroll);
            var peer = AddPeer(scroll);
            await CheckPage("initial page");
            material.SetShaderParameter("v", 0.7f);
            await CheckPage("shared frame tint");
            scroll.Position += new Vector2(0, -18.5f);
            await CheckPage("scroll");
            scroll.MoveChild(holder, 1);
            await CheckPage("reorder");
            var cover = body.GetNode<TextureRect>("Lock");
            cover.Show();
            await RenderWarmupFrame();
            Require(PowerCardFaces.Targets == (ExpectPowerSaving ? 1 : 0), "Visible cover was hidden by a static face.");
            cover.Hide();
            await Settle();
            int coverIndex = cover.GetIndex();
            body.MoveChild(cover, 0);
            await Settle();
            Require(PowerCardFaces.Targets == (ExpectPowerSaving ? 1 : 0), "Invalid layer order reused an old face.");
            body.MoveChild(cover, coverIndex);
            await Settle();
            Require(PowerCardFaces.Targets == (ExpectPowerSaving ? 2 : 0), "Restored layers did not retire the invalid order.");
            scroll.Theme = new Theme();
            await CheckPage("theme");
            LocManager.Instance.Language = "zhs";
            await CheckPage("locale");
            int observed = 0;
            void ObserveDraw() => observed++;
            scroll.Draw += ObserveDraw;
            scroll.QueueRedraw();
            await Settle();
            Require(observed > 0 && PowerCardFaces.Targets == 0, "External grid draw observer reused the page.");
            scroll.Draw -= ObserveDraw;
            await CheckPage("observer detached");
            peer.Scale = Vector2.One;
            await RenderWarmupFrame();
            Require(PowerCardFaces.Targets == (ExpectPowerSaving ? 1 : 0), "Hover did not isolate the enlarged card.");
            scroll.RemoveChild(holder);
            Require(PowerCardFaces.Targets == 0, "Pooled card retained a page target.");
            peer.Scale = holder.Scale;
            Attach(scroll);
            await CheckPage("pooled card re-entry");
            ModManager.Modded = true;
            await RenderWarmupFrame();
            Require(PowerCardFaces.Targets == 0, "Late MOD left a cached card visible.");
            GD.Print($"PASS: real grid card layers, saving={ExpectPowerSaving}, PCK={HasPowerPack}, objects={live}->{steady}, shared grid, tint, art, texts, hover, resize and reuse.");
        }
        finally
        {
            ModManager.Modded = false;
            LocManager.Instance.Language = "eng";
            holder.Free();
            view.Free();
            AndroidSettingsBridge.Enabled = enabled;
            ShaderCompatibilityPatches.RefreshSettings();
        }

        T Add<T>(Node parent, T node) where T : Node
        {
            parent.AddChild(node);
            node.Owner = parent is NCard ? parent : parent.Owner;
            return node;
        }
        NGridCardHolder AddPeer(Control scroll)
        {
            var peer = new NGridCardHolder { SceneFilePath = holder.SceneFilePath, Scale = holder.Scale,
                Position = holder.Position + new Vector2(165, 0) };
            var other = new NCard { SceneFilePath = card.SceneFilePath };
            peer.AddChild(other);
            var container = Add(other, new Control { Name = "CardContainer" });
            var canvas = Add(container, new CanvasGroup { Name = "PortraitCanvasGroup", FitMargin = 1, ClearMargin = 1 });
            Add(canvas, new TextureRect { Name = "Portrait", Position = portrait.Position, Size = portrait.Size,
                ExpandMode = portrait.ExpandMode, StretchMode = portrait.StretchMode, Texture = portrait.Texture });
            Add(canvas, new TextureRect { Name = "AncientPortrait", Visible = false });
            foreach (string name in new[] { "AncientBorder", "AncientTextBg", "Lock" }) Add(container, new TextureRect { Name = name, Visible = false });
            Add(container, new TextureRect { Name = "Frame", Position = frame.Position, Size = frame.Size,
                ExpandMode = frame.ExpandMode, StretchMode = frame.StretchMode, Texture = frame.Texture, Material = material });
            scroll.AddChild(peer);
            if (!HasPowerPack) PowerCardFaces.Observe(other);
            return peer;
        }
        async Task CheckPage(string reason)
        {
            await RenderWarmupFrame();
            Require(PowerCardFaces.Targets == 0, "Stale page after " + reason);
            using var first = view.GetTexture().GetImage();
            await Settle();
            Require(PowerCardFaces.Targets == (ExpectPowerSaving ? 2 : 0), "Page not rebuilt after " + reason);
            Compare(first);
        }
        void Attach(Node parent = null)
        {
            (parent ?? view).AddChild(holder);
            if (!HasPowerPack) PowerCardFaces.Observe(card);
        }
        int Objects() => view.GetRenderInfo(Viewport.RenderInfoType.Canvas, Viewport.RenderInfo.ObjectsInFrame);
        async Task Settle()
        {
            for (int i = 0; i < 5; i++) await RenderWarmupFrame();
        }
        async Task CheckChange(string reason)
        {
            await RenderWarmupFrame();
            Require(PowerCardFaces.Targets == 0, "Stale frame on " + reason);
            using var first = view.GetTexture().GetImage();
            await Settle();
            Require(PowerCardFaces.Targets == (ExpectPowerSaving ? 1 : 0), "No refreshed card after " + reason);
            Compare(first);
        }
        void Compare(Image reference)
        {
            using var cached = view.GetTexture().GetImage();
            for (int y = 0; y < view.Size.Y; y += 5)
                for (int x = 0; x < view.Size.X; x += 5)
                {
                    Color delta = cached.GetPixel(x, y) - reference.GetPixel(x, y);
                    if (Math.Max(Math.Max(Math.Abs(delta.R), Math.Abs(delta.G)), Math.Abs(delta.B)) >= 0.035f)
                        throw new InvalidOperationException($"Card sampling or z-order changed at {x},{y}: {delta}.");
                }
        }
    }
}
