using Godot;
using static Sofaro.Shell.Look;

namespace Sofaro.Shell;

// An object of our own: its body in one mesh, how it stands on the floor, and the screen on it that shows a game.
internal sealed record OwnShape(ArrayMesh Mesh, Transform3D Stands, OwnScreen? Screen = null)
{
    // Tilted towards the player, it stands on its lower edge.
    internal static OwnShape Of(ArrayMesh mesh, Basis turn, float scale = 1, OwnScreen? screen = null)
    {
        var turned = new Transform3D(turn.Scaled(Vector3.One * scale), Vector3.Zero);
        var box = turned * mesh.GetAabb();
        return new(mesh, turned with { Origin = new(0, -box.Position.Y, 0) }, screen);
    }

    // In degrees: first towards the player, then to the side.
    internal static Basis Turned(float tilt, float side = 0) => new Basis(Vector3.Up, Mathf.DegToRad(side)) * new Basis(Vector3.Right, Mathf.DegToRad(tilt));
}

internal sealed record OwnScreen(Vector2 Size, Transform3D Place);

// Our own objects for the worlds of the main menu, for everybody without models. Only boxes with round edges: a tower, a television
// with a console in front of it, and a chip.
internal static class StageShapes
{
    internal static OwnShape World(string key)
    {
        if (key == "controller") return ConsoleShapes.Pad();
        var build = new CaseMesh.Builder();
        void Box(float w, float h, float d, float r, float x, float y, float z, Color colour) => build.Round(new(w, h, d), r, new(x, y, z), colour);
        switch (key)
        {
            case "pc":
                Box(.62f, 1.16f, 1.02f, .03f, 0, .62f, 0, StageDark);
                Box(.56f, 1.08f, .03f, .012f, 0, .62f, .51f, StageTrim);
                foreach (float y in new[] { .95f, .62f, .29f })
                {
                    // A fan: a ring of blades would cost thousands of corners, and from the sofa it is a square with a hub.
                    Box(.34f, .30f, .012f, .006f, 0, y, .527f, StageFan);
                    Box(.26f, .22f, .012f, .006f, 0, y, .533f, StageFanInner);
                    Box(.08f, .08f, .016f, .007f, 0, y, .538f, StageMetal);
                }
                Box(.012f, 1.0f, .85f, .004f, .312f, .62f, 0, StageGlass);
                foreach (float x in new[] { -.22f, .22f }) Box(.10f, .06f, .80f, .015f, x, .03f, 0, StageTrim);
                break;
            case "emu":
                Box(1.42f, 1.06f, .56f, .09f, 0, .66f, -.12f, StageDark);
                Box(.98f, .76f, .50f, .10f, 0, .66f, -.46f, StageDark);
                Box(1.06f, .86f, .09f, .042f, -.11f, .68f, .135f, StageTrim);
                foreach (float x in new[] { -.48f, .48f }) Box(.18f, .14f, .32f, .03f, x, .07f, -.12f, StageTrim);
                foreach (float y in new[] { .96f, .80f }) Box(.10f, .10f, .05f, .024f, .57f, y, .17f, StageLight);
                for (int i = 0; i < 6; i++) Box(.15f, .012f, .02f, .005f, .57f, .60f - i * .042f, .158f, StageTrim);
                // The console and its cartridge, a little to the side.
                Box(.66f, .12f, .44f, .035f, -.30f, .062f, .62f, StageLight);
                Box(.46f, .04f, .23f, .016f, -.30f, .122f, .59f, StageTrim);
                Box(.30f, .23f, .058f, .016f, -.30f, .222f, .58f, StageCartridge);
                foreach (float x in new[] { -.55f, -.05f }) Box(.085f, .03f, .046f, .011f, x, .122f, .75f, StageTrim);
                break;
            // A flat screen with the sign for "play", built from bars.
            case "apps":
                Box(1.66f, .98f, .05f, .02f, 0, .74f, 0, StageTrim);
                Box(1.58f, .90f, .02f, .008f, 0, .74f, .022f, StageDark);
                Box(.10f, .24f, .05f, .02f, 0, .15f, -.03f, StageMetal);
                Box(.62f, .035f, .34f, .015f, 0, .018f, 0, StageMetal);
                const int bars = 11;
                for (int i = 0; i < bars; i++)
                {
                    float tall = .44f * (1 - i / (float)bars);
                    Box(.036f, tall, .02f, .004f, -.17f + i * .036f, .74f, .036f, StageLight);
                }
                break;
            default:
                Box(1.16f, .07f, 1.16f, .02f, 0, .035f, 0, StageBoard);
                Box(.92f, .11f, .92f, .035f, 0, .12f, 0, StageMetal);
                Box(.80f, .012f, .80f, .005f, 0, .178f, 0, StageLid);
                for (int i = 0; i < 9; i++)
                    foreach (float side in new[] { -1f, 1f })
                    {
                        Box(.045f, .016f, .075f, .005f, (i - 4) * .118f, .074f, side * .515f, StageContact);
                        Box(.075f, .016f, .045f, .005f, side * .515f, .074f, (i - 4) * .118f, StageContact);
                    }
                break;
        }
        // The chip lies flat, so it is tilted towards the player.
        return OwnShape.Of(build.Mesh(), OwnShape.Turned(key is "pc" or "emu" or "apps" ? 0 : 58), 1, key == "emu" ? new(new(.94f, .72f), new(Basis.Identity, new(-.11f, .68f, .182f))) : null);
    }
}
