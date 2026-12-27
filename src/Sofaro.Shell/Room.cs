using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

internal sealed class Room
{
    private readonly Godot.Environment environment = Look.Environment();
    private readonly OmniLight3D spill = new()
    {
        Position = Look.Spill,
        LightEnergy = Look.Energy.Spill,
        OmniRange = Look.SpillRange,
        OmniAttenuation = Look.SpillFalloff,
        LightCullMask = 2,
        LightSpecular = 0
    };
    private readonly SpotLight3D key, rim, row;
    private readonly Node3D lighting = new(), wallGlows = new();

    // Where the camera is, where it looks, and how far the lights moved with the selected case.
    private readonly record struct View(Vector3 Eye, Vector3 Target, float Fov, Vector3 Light, float Rim = 1, float Mix = Look.RimMix, float Gloss = 1, float Ambient = Look.AmbientMix, float Wide = 1, float Key = 1, float Mirror = 0)
    {
        internal static View Of(Pose pose) => pose switch
        {
            Pose.Shelf => new(Look.ShelfEye, Look.ShelfTarget, Look.ShelfFov, Look.ShelfPose(0).Position - Look.Selected, Wide: Look.WallOnShelf),
            Pose.Details => new(Look.DetailsEye, Look.DetailsTarget, Look.DetailsFov, Look.DetailsPosition - Look.Selected, Key: Look.DetailsKey),
            Pose.Stage => new(Look.StageEye, Look.StageTarget, Look.Fov, Look.StageLamps, Look.StageRimPower, Look.StageRimMix, Look.StageGloss, Look.StageAmbientMix, Key: Look.StageKey, Mirror: Look.StageGlowMirror),
            _ => new(Look.Eye, Look.Target, Look.Fov, Vector3.Zero)
        };

        internal View To(View end, float t) =>
            new(Eye.Lerp(end.Eye, t), Target.Lerp(end.Target, t), Mathf.Lerp(Fov, end.Fov, t), Light.Lerp(end.Light, t), Mathf.Lerp(Rim, end.Rim, t), Mathf.Lerp(Mix, end.Mix, t),
                Mathf.Lerp(Gloss, end.Gloss, t), Mathf.Lerp(Ambient, end.Ambient, t), Mathf.Lerp(Wide, end.Wide, t), Mathf.Lerp(Key, end.Key, t),
                Mathf.Lerp(Mirror, end.Mirror, t));
    }

    private View from = View.Of(Pose.Row), now = View.Of(Pose.Row), to = View.Of(Pose.Row);

    internal void Begin(Pose pose)
    {
        covers = pose != Pose.Stage; // The stage says itself when a case stands on it.
        if (pose == Pose.Stage) Still(); // The large object there moves by itself.
        fresh = true;
        from = now;
        to = View.Of(pose);
        // It lights the cases behind the selected one, and the others show none.
        row.Visible = pose is Pose.Row or Pose.Shelf;
    }

    internal void Move(float progress)
    {
        now = progress >= 1 ? to : from.To(to, progress);
        fresh = true;
        Camera.Fov = now.Fov;
        Aim();
        lighting.Position = now.Light;
        Lamps();
        // The wall stays fixed in depth. Moving the quads back would bury them in it.
        wallGlows.Position = Vector3.Right * now.Light.X;
        foreach (var one in reflected)
        {
            one.Quad.Visible = now.Mirror > 0;
            one.Material.SetShaderParameter(energyName, one.Power * now.Mirror);
        }
    }

    private Vector3 drift;
    private void Aim() => Camera.LookAtFromPosition(now.Eye + drift, now.Target + drift * .25f);

    // Dust and the picture on the wall. Made when the first pictures are through, or the start would take longer.
    private readonly SubViewport view;
    private readonly WallShow<ImageTexture> wall = new(texture => texture.Dispose());
    private readonly List<MeshInstance3D> hangs = [];
    private MultiMeshInstance3D? dust;
    private readonly float[] motes = new float[RoomLife.Motes * 16]; // As the engine wants them, all in one call.
    private static readonly StringName artName = "art", cropName = "crop", energyName = "energy";
    private ShaderMaterial? dustLook;
    private double alive;
    private bool lives, fresh = true; // Fresh: it was put away meanwhile, so everything is said again.

    // The large picture of the selected game. Null: there is none. Fits: it belongs to the game that is selected now.
    internal void Wall(ImageTexture? picture, bool fits) => wall.Give(picture, fits);

    // Once per picture while the row is seen. True: it has to be drawn. Moves: not with reduced motion, then only the picture on the wall changes.
    internal bool Live(float seconds, bool moves)
    {
        if (Engine.GetFramesDrawn() < Look.LifeAfterPictures) return false;
        if (dust == null) Furnish();
        bool rich = !Look.HighContrast, news = wall.Tick(seconds, moves) || lives != moves || fresh;
        if (!moves && !news) return false;
        (lives, fresh) = (moves, false);
        if (moves) alive += seconds;
        var (x, y, z) = moves ? RoomLife.Drift(alive) : default;
        drift = new(x, y, z);
        Aim();
        for (int i = 0; i < glows.Count; i++)
            glows[i].Material.SetShaderParameter(energyName, Glow(i) * (rich ? 1 - Look.WallTakes * wall.Strength : 1) * (moves ? RoomLife.Breath(alive, i % 2 != 0) : 1));
        dust!.Visible = moves && rich;
        if (dust.Visible)
        {
            for (int i = 0; i < RoomLife.Motes; i++)
            {
                var mote = RoomLife.Mote(i, alive);
                // Three rows of the place, then four numbers of our own.
                (motes[i * 16 + 3], motes[i * 16 + 7], motes[i * 16 + 11], motes[i * 16 + 12]) = (mote.X, mote.Y, mote.Z, mote.Light);
            }
            dust.Multimesh.Buffer = motes;
        }
        for (int i = 0; i < hangs.Count; i++)
        {
            bool hung = hangs[i].Visible;
            hangs[i].Visible = rich && wall.On != null;
            if (!hangs[i].Visible)
            {
                if (hung) ((ShaderMaterial)hangs[i].MaterialOverride).SetShaderParameter(artName, default); // Or it would keep the picture.
                continue;
            }
            int way = i == 0 ? 1 : -1;
            (hangs[i].Position, hangs[i].Scale) = (Look.WallStands(now.Wide) * new Vector3(1, way, 1), new(now.Wide, way * now.Wide, 1));
            var material = (ShaderMaterial)hangs[i].MaterialOverride;
            material.SetShaderParameter(artName, wall.On!);
            material.SetShaderParameter(cropName, Math.Min(1, (float)wall.On!.GetWidth() / wall.On.GetHeight() * Look.WallShown.Y / Look.WallShown.X));
            material.SetShaderParameter(energyName, wall.Strength * (i == 0 ? Look.WallLight : Look.WallMirror));
        }
        return true;
    }

    private void Furnish()
    {
        dustLook = new ShaderMaterial { Shader = new Shader { Code = Look.DustShader } };
        dust = new()
        {
            Multimesh = new() { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseCustomData = true, Mesh = new QuadMesh { Size = Vector2.One * Look.MoteSize }, InstanceCount = RoomLife.Motes },
            MaterialOverride = dustLook,
            CustomAabb = new(new(-9, -2, -9), new(18, 9, 18)),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        view.AddChild(dust);
        var shader = new Shader { Code = Look.WallShader };
        // The second one is its reflection in the floor.
        for (int i = 0; i < 2; i++)
        {
            var material = new ShaderMaterial { Shader = shader };
            material.SetShaderParameter("middle", Look.WallTop);
            var hang = new MeshInstance3D
            {
                Mesh = new QuadMesh { Size = Look.WallShown },
                MaterialOverride = material,
                Visible = false,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            hangs.Add(hang);
            view.AddChild(hang);
        }
        for (int i = 0; i < RoomLife.Motes; i++) motes[i * 16] = motes[i * 16 + 5] = motes[i * 16 + 10] = 1; // Not turned.
        Dust();
    }

    private void Dust() => dustLook?.SetShaderParameter("tint", tint.Lerp(Look.White, Look.MoteTint));

    private void Still()
    {
        (drift, lives, fresh) = (Vector3.Zero, false, true);
        if (dust != null) dust.Visible = false;
        foreach (var hang in hangs) hang.Visible = false;
        for (int i = 0; i < glows.Count; i++) glows[i].Material.SetShaderParameter(energyName, Glow(i));
    }

    // A game runs, and it needs the memory of the graphics card.
    internal void Rest()
    {
        foreach (var hang in hangs) ((ShaderMaterial)hang.MaterialOverride).SetShaderParameter(artName, default);
        wall.Clear();
        Still();
        Aim();
    }

    private Color tint = Look.White;

    private bool covers = true;

    // Covers are lit so that their colours are right, everything else like in a photo.
    internal void Covers(bool stand)
    {
        if (covers == stand) return;
        covers = stand;
        Lamps();
        for (int i = 0; i < glows.Count; i++) glows[i].Material.SetShaderParameter(energyName, Glow(i));
    }

    // The straight curve leaves the light on the wall a little darker.
    private float Glow(int i) => Look.Glows[i].Power * (covers ? Look.CoverGlow : 1);

    // A cover may take the colour of the room, a console has its own.
    private void Lamps()
    {
        Look.Develop(environment, covers);
        (key.LightEnergy, key.SpotAngle, key.ShadowOpacity) = covers ? (Look.CoverKey * now.Key, Look.CoverAngle, 0) : (Look.Energy.Key * now.Key, Look.KeyLight.Angle, 1);
        (rim.LightEnergy, rim.LightColor, rim.LightSpecular) = (Look.Energy.Rim * now.Rim, tint.Lerp(Look.White, now.Mix), Look.RimLight.Specular * now.Gloss);
        environment.AmbientLightColor = tint.Lerp(Look.White, now.Ambient);
    }

    private readonly List<(ShaderMaterial Material, bool Far)> glows = [];
    private readonly List<(MeshInstance3D Quad, ShaderMaterial Material, float Power, bool Far)> reflected = []; // The light on the wall, as the floor shows it on the stage.
    internal readonly Camera3D Camera = new() { Fov = Look.Fov };

    internal Room(SubViewport view)
    {
        this.view = view;
        view.AddChild(new WorldEnvironment { Environment = environment });
        view.AddChild(Camera);
        Camera.LookAtFromPosition(Look.Eye, Look.Target);
        var floor = Look.Material(Look.Floor, Look.FloorRoughness);
        floor.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
        floor.MetallicSpecular = Look.FloorSpecular;
        view.AddChild(new MeshInstance3D
        {
            Mesh = new PlaneMesh { Size = Look.FloorSize },
            MaterialOverride = floor,
            Position = Look.FloorPosition,
            Layers = 2
        });
        view.AddChild(new MeshInstance3D
        {
            Mesh = new QuadMesh { Size = Look.WallSize },
            Position = Look.WallPosition,
            MaterialOverride = Look.Material(Look.Wall, Look.WallRoughness)
        });
        view.AddChild(lighting);
        view.AddChild(wallGlows);
        var shader = new Shader { Code = Look.GlowShader };
        foreach (var glow in Look.Glows)
        {
            var material = new ShaderMaterial { Shader = shader };
            material.SetShaderParameter("energy", glow.Power);
            glows.Add((material, glow.Far));
            (glow.Horizontal ? lighting : wallGlows).AddChild(new MeshInstance3D
            {
                Mesh = new QuadMesh { Size = glow.Size },
                MaterialOverride = material,
                Position = glow.Position,
                RotationDegrees = glow.Horizontal ? Vector3.Left * 90 : Vector3.Zero,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
        }
        foreach (var glow in Look.Glows.Where(one => !one.Horizontal))
        {
            var material = new ShaderMaterial { Shader = shader };
            var quad = new MeshInstance3D
            {
                Mesh = new QuadMesh { Size = glow.Size },
                MaterialOverride = material,
                Position = glow.Position * new Vector3(1, -1, 1),
                Visible = false,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            reflected.Add((quad, material, glow.Power, glow.Far));
            wallGlows.AddChild(quad);
        }
        lighting.AddChild(spill);
        key = Spot(lighting, Look.KeyLight, Look.Energy.Key);
        key.LightColor = Look.Key;
        rim = Spot(lighting, Look.RimLight, Look.Energy.Rim);
        row = Spot(lighting, Look.RowLight, Look.CoverRow);
        Lamps();
    }

    private static SpotLight3D Spot(Node parent, Look.Spot style, float energy)
    {
        var light = new SpotLight3D
        {
            LightEnergy = energy,
            SpotAngle = style.Angle,
            SpotRange = Look.Range,
            SpotAttenuation = Look.Falloff,
            SpotAngleAttenuation = Look.AngleFalloff,
            LightSize = style.Size,
            LightSpecular = style.Specular,
            LightCullMask = 1,
            ShadowEnabled = true,
            ShadowBlur = Look.Blur
        };
        if (Look.Compatibility)
        {
            light.ShadowBias = Look.GlShadowBias;
            light.ShadowNormalBias = Look.GlNormalBias;
            light.ShadowBlur = Look.GlBlur;
        }
        parent.AddChild(light);
        light.LookAtFromPosition(style.Position, style.Target);
        return light;
    }

    internal void Light(CoverPalette palette)
    {
        var main = Look.Tint(palette.Main);
        var far = Look.Tint(palette.Far);
        spill.LightColor = main;
        tint = main;
        Dust();
        Lamps();
        row.LightColor = main.Lerp(Look.White, Look.RowMix);
        foreach (var glow in glows) glow.Material.SetShaderParameter("tint", glow.Far ? far : main);
        foreach (var one in reflected) one.Material.SetShaderParameter("tint", one.Far ? far : main);
    }
}
