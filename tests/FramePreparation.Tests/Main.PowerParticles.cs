using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using STS2Mobile.Patches;

// Exercise the actual Harmony boundaries. Only the managed game types are
// fixtures: the Godot nodes, materials, signals and renderer are real.
namespace MegaCrit.Sts2.Core.Nodes.Events
{
    public partial class NEventLayout : Control
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void AddVfxAnchoredToPortrait(Node effect) => AddChild(effect);
    }
}

namespace MegaCrit.Sts2.Core.Nodes.Vfx
{
    public partial class NOilSpillVfx : Node
    {
        public GpuParticles2D _sprayParticles, _rainDropParticles;
        public int Initial;
        public override void _Ready() => Initial = _sprayParticles.Amount;
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void TurnOnSprayAttack() { _sprayParticles.Amount = 2000; _sprayParticles.Emitting = true; }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void TurnOnDeathSpray() { _sprayParticles.Amount = 500; _sprayParticles.Emitting = true; }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void TurnOnSlamSpray()
        {
            _rainDropParticles.OneShot = false;
            _rainDropParticles.Amount = 800;
            _rainDropParticles.Lifetime = 0.75;
            _rainDropParticles.Restart();
        }
        public void Spray(bool death) { if (death) TurnOnDeathSpray(); else TurnOnSprayAttack(); }
        public void Slam() => TurnOnSlamSpray();
    }

    public partial class NWaterfallGiantVfx : Node
    {
        public GpuParticles2D _steamLeakParticles1, _steamLeakParticles2, _steamLeakParticles3;
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void Buildup1() => _steamLeakParticles1.Amount = _steamLeakParticles2.Amount = _steamLeakParticles3.Amount = 8;
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void Buildup3() => _steamLeakParticles1.Amount = _steamLeakParticles2.Amount = _steamLeakParticles3.Amount = 28;
        public void Steam(bool high) { if (high) Buildup3(); else Buildup1(); }
    }
}

public partial class Main
{
    private static GpuParticles2D StockEmitter(Node root, Node parent, string name, string texture, int count)
    {
        string path = "res://images/vfx/" + texture + ".png";
        if (ResourceLoader.GetCachedRef(path) is not Texture2D image)
        {
            image = RenderWarmupWhiteTexture();
            image.TakeOverPath(path);
        }
        var process = new ParticleProcessMaterial { ParticleFlagDisableZ = true, Gravity = Vector3.Zero };
        process.TakeOverPath(root.SceneFilePath + "::ParticleProcessMaterial_" + name);
        return AddArt(root, parent, new GpuParticles2D { Name = name, Texture = image, Amount = count,
            Emitting = false, FixedFps = 60, ProcessMaterial = process });
    }

    private static void CheckParticleEvents(SubViewport view)
    {
        bool saving = ExpectPowerSaving;
        const string oilPath = "res://scenes/creature_visuals/sludge_spinner.tscn";
        var oil = CreatureArt(oilPath, out var body);
        var slot = AddArt(oil, body, new Node2D { Name = "MouthSpraySlot" });
        const string sprite = "monsters/sludge_spinner/sludge_spinner_";
        var spray = StockEmitter(oil, slot, "SprayParticles", sprite + "particle_1", 2000);
        var rain = StockEmitter(oil, slot, "RainDropParticles", sprite + "drop_particle", 30);
        rain.OneShot = true;
        var spill = AddArt(oil, body, new NOilSpillVfx { _sprayParticles = spray, _rainDropParticles = rain });
        view.AddChild(oil);
        Require(spill.Initial == (saving ? 500 : 2000) && !spray.Emitting && rain.OneShot,
            "Spray must be sized before the controller starts without starting it early.");
        for (int i = 0; i < 2; i++)
        {
            spill.Spray(true);
            Require(spray.Amount == (saving ? 125 : 500) && spray.Emitting, "Death spray lost its event-specific count.");
            spill.Spray(false);
            spill.Slam();
            Require(spray.Amount == spill.Initial && rain.Amount == (saving ? 200 : 800) && !rain.OneShot && rain.Emitting &&
                rain.Lifetime == 0.75 && spray.FixedFps == 60, "Repeated spray/slam changed timing or scaled an already scaled count.");
        }
        spray.TrailEnabled = true;
        spill.Spray(false);
        Require(spray.Amount == 2000, "A trail added after Ready must opt out at the next event.");
        oil.Free();

        var giant = CreatureArt("res://scenes/creature_visuals/waterfall_giant.tscn", out var rig);
        var leaks = new GpuParticles2D[3];
        for (int i = 1; i <= 3; i++)
        {
            var anchor = AddArt(giant, rig, new Node2D { Name = "SteamLeakSlot" + i });
            leaks[i - 1] = StockEmitter(giant, anchor, "steamLeakParticles" + i, "monsters/the_insatiable/sand_cloud", 7);
        }
        var controller = AddArt(giant, rig, new NWaterfallGiantVfx { _steamLeakParticles1 = leaks[0],
            _steamLeakParticles2 = leaks[1], _steamLeakParticles3 = leaks[2] });
        view.AddChild(giant);
        controller.Steam(false);
        foreach (var p in leaks) Require(p.Amount == (saving ? 6 : 8) && !p.Emitting, "Early buildup must size all three vents equally.");
        controller.Steam(true);
        foreach (var p in leaks) Require(p.Amount == (saving ? 21 : 28), "Late buildup must size all three vents equally.");
        var foreign = new ParticleProcessMaterial { ParticleFlagDisableZ = true };
        foreign.TakeOverPath("res://mods/steam.tres");
        leaks[1].ProcessMaterial = foreign;
        controller.Steam(false);
        foreach (var p in leaks) Require(p.Amount == 8, "A foreign steam material must opt out the whole chained assignment.");
        giant.Free();
    }

    private async Task CheckParticleVariants(NGame game)
    {
        var view = new SubViewport { Size = new Vector2I(128, 96), World2D = new World2D(), Disable3D = true,
            TransparentBg = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        game.AddChild(view);
        try
        {
            bool saving = ExpectPowerSaving;
            CheckParticleEvents(view);
            var room = new NCombatRoom { SceneFilePath = PowerRoom };
            var host = AddArt(room, room, new Control { Name = "CombatVfxContainer" });
            view.AddChild(room);
            var effect = new Node2D { SceneFilePath = PowerVfx + "vfx_smoke_puff.tscn" };
            var cloud = StockEmitter(effect, effect, "Clouds", "shared_use/smoke_vfx", 18);
            cloud.Position = new Vector2(64, 48);
            cloud.OneShot = true;
            cloud.Explosiveness = 1;
            cloud.Lifetime = 2;
            var original = cloud.ProcessMaterial;
            GpuParticles2D Protected(string name)
            {
                var sibling = AddArt(effect, effect, new GpuParticles2D { Name = name, Texture = cloud.Texture, Amount = 18,
                    Emitting = false, OneShot = true, ProcessMaterial = original });
                return sibling;
            }
            var signaled = Protected("Signaled");
            int finished = 0;
            signaled.Finished += () => finished++;
            signaled.Lifetime = 0.03;
            signaled.Explosiveness = 1;
            var owned = Protected("Foreign");
            owned.Owner = null;
            var child = Protected("Secondary");
            child.SubEmitter = new NodePath("../Signaled");
            var collision = Protected("Collision");
            var physics = new ParticleProcessMaterial { ParticleFlagDisableZ = true, CollisionMode = ParticleProcessMaterial.CollisionModeEnum.Rigid };
            physics.TakeOverPath(effect.SceneFilePath + "::ParticleProcessMaterial_physics");
            collision.ProcessMaterial = physics;
            host.AddChild(effect);
            Require(cloud.Amount == (saving ? 9 : 18) && cloud.ProcessMaterial == original && !cloud.Emitting && cloud.FixedFps == 60 &&
                cloud.OneShot && cloud.Lifetime == 2 && cloud.Explosiveness == 1, "A dormant timed puff must keep its cadence and motion.");
            foreach (var p in new[] { signaled, owned, child, collision }) Require(p.Amount == 18, "Changed protected emitter: " + p.Name);
            host.RemoveChild(effect);
            host.AddChild(effect);
            cloud.Restart();
            signaled.Restart();
            for (int i = 0; i < 4; ++i) await RenderWarmupFrame();
            using (var frame = view.GetTexture().GetImage())
                Require(cloud.Emitting && cloud.Amount == (saving ? 9 : 18) && frame.GetPixel(64, 48).A > 0,
                    "A reused emitter must still draw after Restart without losing slots on each reentry.");
            await ToSignal(GetTree().CreateTimer(0.08), SceneTreeTimer.SignalName.Timeout);
            Require(finished == 1, "The original completion signal must still fire once.");
            room.Free();
            if (HasPowerPack) await CheckPackedParticles(view, saving);
            GD.Print($"PASS: power particle variants={saving}, spray/vent events, exclusions, pooled Restart, one-shot signal and pixels.");
        }
        finally { view.Free(); }
    }

    // The three fixtures below are artwork-only scenes, with no game scripts
    // or nested scenes. Use their actual process resources, not a path stub.
    private async Task CheckPackedParticles(SubViewport view, bool saving)
    {
        static Node ReadArt(string path)
        {
            string text = FileAccess.GetFileAsString(path);
            Require(!text.Contains("type=\"Script\"") && !text.Contains("type=\"PackedScene\"") && !text.Contains("script ="),
                "Unexpected scripted particle fixture: " + path);
            return ResourceLoader.Load<PackedScene>(path).Instantiate();
        }
        var fog = ReadArt("res://scenes/backgrounds/vantom_boss/layers/vantom_boss_bg_00_a.tscn");
        var high = fog.GetNode<GpuParticles2D>("sparkles7");
        int before = high.Amount;
        PowerSavingBackgrounds.Reduce(fog);
        PowerSavingBackgrounds.Reduce(fog);
        Require(high.Amount == (saving ? 625 : before) && high.FixedFps == (saving ? 30 : 0) && high.Preprocess == 5 &&
            high.Lifetime == 5 && high.LocalCoords && high.Emitting, "Boss sparkle stream must retain its initialized motion and lifetime.");
        int after = high.Amount;
        fog.Free();

        var art = ReadArt(PowerVfx + "events/tea_master_vfx.tscn");
        var eventLayout = new NEventLayout();
        var smoke = art.GetNode<GpuParticles2D>("tea_pot_vapor");
        var amber = art.GetNode<GpuParticles2D>("square_specks_red");
        var second = art.GetNode<GpuParticles2D>("square_specks_red2");
        var mote = art.GetNode<GpuParticles2D>("idle_specks");
        var initialCounts = (Amber: amber.Amount, Vapor: smoke.Amount);
        var original = (ParticleProcessMaterial)amber.ProcessMaterial;
        Require(original.TurbulenceEnabled && second.ProcessMaterial == original, "Expected shared turbulent tea-particle input.");
        eventLayout.AddVfxAnchoredToPortrait(art);
        var first = (ParticleProcessMaterial)amber.ProcessMaterial;
        var drift = (ParticleProcessMaterial)mote.ProcessMaterial;
        Require(smoke.Amount == (saving ? 17 : initialCounts.Vapor) && amber.Amount == (saving ? 15 : initialCounts.Amber) && first.TurbulenceEnabled != saving &&
            drift.TurbulenceEnabled != saving && original.TurbulenceEnabled && (first != second.ProcessMaterial) == saving &&
            first.ColorRamp == original.ColorRamp && first.AlphaCurve == original.AlphaCurve && first.ScaleCurve == original.ScaleCurve &&
            first.EmissionShape == original.EmissionShape && first.Color == original.Color && first.AngularVelocityMax == original.AngularVelocityMax,
            "Portrait motion must preserve the original ramps, spawn and tint without writing into another emitter.");
        // Draw one sprite against transparent black. Keep its real scale,
        // alpha and colour ramps, and place its authored emission box in view.
        var light = (GpuParticles2D)mote.Duplicate();
        light.Texture = RenderWarmupWhiteTexture();
        light.GlobalPosition = new Vector2(64, 48);
        light.Modulate = new Color(1, 1, 1, 1);
        light.ProcessMaterial = drift.Duplicate() as Material;
        var sample = (ParticleProcessMaterial)light.ProcessMaterial;
        sample.Color = Colors.White;
        sample.EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Point;
        sample.Gravity = new Vector3(0, -2, 0);
        sample.InitialVelocityMin = sample.InitialVelocityMax = 4;
        sample.ScaleMin = sample.ScaleMax = 4;
        light.UseFixedSeed = true;
        light.Seed = 123;
        light.Preprocess = 0.6;
        view.AddChild(light);
        for (int i = 0; i < 2; i++) await RenderWarmupFrame();
        using (var image = view.GetTexture().GetImage())
            Require(image.GetUsedRect().HasArea(), "The alternate process must produce visible particles after prewarming.");
        light.Free();
        eventLayout.Free();

        var mushroom = CreatureArt("res://scenes/creature_visuals/flyconid.tscn", out var rig);
        var spores = AddArt(mushroom, rig, ReadArt(PowerVfx + "monsters/flyconid_spores_vfx.tscn"));
        var frail = spores.GetNode<CpuParticles2D>("FrailSpores");
        var vulnerable = spores.GetNode<CpuParticles2D>("VulnerableSpores");
        frail.Emitting = vulnerable.Emitting = false;
        view.AddChild(mushroom);
        Require(frail.Amount == (saving ? 125 : 500) && vulnerable.Amount == frail.Amount && !frail.Visible && !vulnerable.Visible &&
            !frail.Emitting && !vulnerable.Emitting && frail.ColorInitialRamp != vulnerable.ColorInitialRamp,
            "Dormant spore colors and the controller-driven cast must remain independent.");
        GD.Print($"PASS: packed emitters Vantom {before}->{after}, spores per color {frail.Amount}, original event ramps and GLES drawing.");
        mushroom.Free();
    }
}
