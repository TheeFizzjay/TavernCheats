using System;
using System.Collections.Generic;
using MelonLoader;
using TaleVr;
using UnityEngine;

[assembly: MelonInfo(typeof(TaleVrExample.ExampleMod), "TaleVr Menu Example", "1.0.0", "fizzjay")]
[assembly: MelonGame(null, null)]

namespace TaleVrExample
{
    public sealed class SwatchRow : VrWidget
    {
        readonly Color[] colors;
        readonly Action<Color> picked;

        public SwatchRow(string label, Color[] colors, Action<Color> picked) : base(label)
        {
            this.colors = colors;
            this.picked = picked;
        }

        public override float Height { get { return 84f; } }

        protected override void Build(float width)
        {
            var plank = Plank(width);
            for (int i = 0; i < colors.Length; i++)
            {
                Color color = colors[i];
                var chip = VrDraw.Panel(plank.rectTransform, width - (colors.Length - i) * 72f - 8f, 12f, 60f, 60f, color);
                AddHit(chip).Click = () => picked(color);
            }
        }
    }

    public sealed class ExampleMod : MelonMod
    {
        readonly List<GameObject> spawned = new List<GameObject>();
        VrMenu menu;
        Light lantern;
        Color spawnColor = VrTheme.Brass;

        public override void OnLateUpdate()
        {
            var head = Camera.main;
            if (menu == null)
            {
                if (head == null) return;
                menu = Build();
            }
            menu.Tick();
            if (lantern != null && head != null) lantern.transform.position = head.transform.position;
        }

        VrMenu Build()
        {
            var built = new VrMenu("Township Tools");

            var player = built.Tab("Player");
            player.Header("Player");
            player.Toggle("Lantern", false, SetLantern).Hint("A warm light that follows your head");
            player.Slider("Game speed", 0.1f, 3f, 1f, v => Time.timeScale = v, 0.1f);
            player.TextField("Name", "", null).Submitted += name => built.Toast("Well met, " + name);

            var world = built.Tab("World");
            world.Slider("Gravity", -20f, 0f, Physics.gravity.y, v => Physics.gravity = new Vector3(0f, v, 0f), 0.5f);
            var shape = world.Dropdown("Shape", new[] { "Cube", "Sphere", "Capsule", "Cylinder" }, 0, null);
            var amount = world.Stepper("Amount", 1, 10, 1, null);
            world.Add(new SwatchRow("Colour", new[] { VrTheme.Brass, VrTheme.Moss, VrTheme.Ember, VrTheme.Iron }, c => spawnColor = c));
            world.Button("Spawn in front of me", () => Spawn(shape.Value, amount.Value));
            world.Button("Remove spawned", RemoveSpawned).Hint("Deletes everything this menu spawned");

            var items = built.Tab("Items");
            foreach (var entry in new[] { "Iron pickaxe", "Copper axe", "Iron hammer", "Short sword", "Wooden shield", "Torch", "Bow", "Arrow", "Apple", "Mushroom stew", "Iron ingot", "Oak log" })
            {
                string item = entry;
                items.Button(item, () => built.Toast("Hook up giving: " + item));
            }

            var settings = built.Tab("Settings");
            settings.Stepper("Menu size %", 60, 150, 100, v => built.Scale = v / 100f, 10);
            settings.Stepper("Laser angle", 0, 70, 40, v => built.Pointer.PitchOffset = v, 5);
            settings.Button("Recenter menu", built.Recenter);

            return built;
        }

        void SetLantern(bool on)
        {
            if (lantern == null)
            {
                var go = new GameObject("TaleVr Lantern");
                UnityEngine.Object.DontDestroyOnLoad(go);
                lantern = go.AddComponent<Light>();
                lantern.type = LightType.Point;
                lantern.range = 14f;
                lantern.intensity = 1.6f;
                lantern.color = VrTheme.Hex(0xFFC777);
            }
            lantern.enabled = on;
        }

        void Spawn(int shape, int count)
        {
            var head = Camera.main;
            if (head == null) return;
            var types = new[] { PrimitiveType.Cube, PrimitiveType.Sphere, PrimitiveType.Capsule, PrimitiveType.Cylinder };
            var shader = Shader.Find("Sprites/Default");
            for (int i = 0; i < count; i++)
            {
                var item = GameObject.CreatePrimitive(types[shape]);
                item.transform.localScale = Vector3.one * 0.2f;
                item.transform.position = head.transform.position + head.transform.forward * 1.5f + Vector3.up * (i * 0.25f);
                var renderer = item.GetComponent<Renderer>();
                if (shader != null) renderer.material = new Material(shader);
                renderer.material.color = spawnColor;
                item.AddComponent<Rigidbody>();
                spawned.Add(item);
            }
        }

        void RemoveSpawned()
        {
            foreach (var item in spawned)
                if (item != null) UnityEngine.Object.Destroy(item);
            spawned.Clear();
        }
    }
}
