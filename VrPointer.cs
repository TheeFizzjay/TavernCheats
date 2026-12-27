using UnityEngine;
using UnityEngine.XR;

namespace TaleVr
{
    public sealed class VrHand
    {
        public readonly XRNode Node;
        public Transform Override;
        public Ray Ray;
        public bool Tracked;
        public bool Trigger;
        public bool TriggerDown;
        public bool Grip;
        public bool GripDown;
        public bool ToggleDown;
        public Vector2 Stick;
        bool toggleHeld;
        InputDevice device;

        internal VrHand(XRNode node)
        {
            Node = node;
        }

        internal void Poll(Transform origin, float pitch, InputFeatureUsage<bool> toggleUsage)
        {
            if (!device.isValid) device = InputDevices.GetDeviceAtXRNode(Node);

            bool wasTrigger = Trigger;
            bool wasGrip = Grip;
            bool wasToggle = toggleHeld;
            float squeeze;
            device.TryGetFeatureValue(CommonUsages.trigger, out squeeze);
            Trigger = squeeze > (wasTrigger ? 0.35f : 0.7f);
            device.TryGetFeatureValue(CommonUsages.gripButton, out Grip);
            device.TryGetFeatureValue(toggleUsage, out toggleHeld);
            device.TryGetFeatureValue(CommonUsages.primary2DAxis, out Stick);
            TriggerDown = Trigger && !wasTrigger;
            GripDown = Grip && !wasGrip;
            ToggleDown = toggleHeld && !wasToggle;

            Vector3 position;
            Quaternion rotation;
            if (Override != null)
            {
                Ray = new Ray(Override.position, Override.forward);
                Tracked = true;
            }
            else if (device.TryGetFeatureValue(CommonUsages.devicePosition, out position) && device.TryGetFeatureValue(CommonUsages.deviceRotation, out rotation))
            {
                if (origin != null)
                {
                    position = origin.TransformPoint(position);
                    rotation = origin.rotation * rotation;
                }
                Ray = new Ray(position, rotation * Quaternion.Euler(pitch, 0f, 0f) * Vector3.forward);
                Tracked = true;
            }
            else
            {
                Tracked = false;
            }
        }
    }

    public sealed class VrPointer
    {
        public readonly VrHand Left = new VrHand(XRNode.LeftHand);
        public readonly VrHand Right = new VrHand(XRNode.RightHand);
        public XRNode ActiveHand = XRNode.RightHand;
        public XRNode ToggleHand = XRNode.LeftHand;
        public InputFeatureUsage<bool> ToggleButton = CommonUsages.secondaryButton;
        public float PitchOffset = 40f;
        LineRenderer line;

        public VrHand Active { get { return Get(ActiveHand); } }

        public VrHand Get(XRNode node)
        {
            return node == XRNode.LeftHand ? Left : Right;
        }

        public static void Haptic(XRNode node, float amplitude, float seconds)
        {
            var target = InputDevices.GetDeviceAtXRNode(node);
            if (target.isValid) target.SendHapticImpulse(0u, amplitude, seconds);
        }

        internal void Poll(Transform origin)
        {
            Left.Poll(origin, PitchOffset, ToggleButton);
            Right.Poll(origin, PitchOffset, ToggleButton);
        }

        internal void Beam(bool visible, Vector3 from, Vector3 to)
        {
            if (line == null)
            {
                if (!visible) return;
                var go = new GameObject("TaleVr Beam");
                Object.DontDestroyOnLoad(go);
                line = go.AddComponent<LineRenderer>();
                line.positionCount = 2;
                line.useWorldSpace = true;
                line.startWidth = 0.004f;
                line.endWidth = 0.0015f;
                var shader = Shader.Find("Sprites/Default");
                if (shader == null) shader = Shader.Find("UI/Default");
                if (shader != null) line.material = new Material(shader);
                line.startColor = VrTheme.Brass;
                line.endColor = VrTheme.Cream;
            }
            line.enabled = visible;
            if (!visible) return;
            line.SetPosition(0, from);
            line.SetPosition(1, to);
        }

        internal void Dispose()
        {
            if (line != null) Object.Destroy(line.gameObject);
        }

        internal static bool Raycast(RectTransform area, Ray ray, out Vector3 point, out float distance)
        {
            point = Vector3.zero;
            if (!new Plane(area.forward, area.position).Raycast(ray, out distance))
            {
                distance = -1f;
                return false;
            }
            point = ray.GetPoint(distance);
            Vector3 local = area.InverseTransformPoint(point);
            return area.rect.Contains(new Vector2(local.x, local.y));
        }
    }
}
