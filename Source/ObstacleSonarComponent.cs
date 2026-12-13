using System;
using System.Collections.Generic;
using System.Globalization;
using Barotrauma;
using Barotrauma.Items.Components;
using FarseerPhysics;
using FarseerPhysics.Dynamics;
using Microsoft.Xna.Framework;

namespace ProgrammableController
{
    /// <summary>避障声纳：沿指定角度发射一条射线，输出到地形的距离。</summary>
    public sealed class ObstacleSonarComponent : ItemComponent
    {
        [Editable]
        [Serialize(1000f, IsPropertySaveable.Yes, "Scan range (world units).")]
        public float Range { get; set; }

        [Editable]
        [Serialize(0.05f, IsPropertySaveable.Yes, "Scan interval in seconds.")]
        public float ScanInterval { get; set; }

        private float timer;
        private bool enabled = true;
        private float angle;
        private readonly Dictionary<string, string> lastSent = new Dictionary<string, string>();

        public ObstacleSonarComponent(Item item, ContentXElement element) : base(item, element)
        {
            IsActive = true;
        }

        public override void ReceiveSignal(Signal signal, Connection connection)
        {
            base.ReceiveSignal(signal, connection);
            if (connection.Name == "angle_in")
            {
                if (float.TryParse(signal.value, NumberStyles.Float, CultureInfo.InvariantCulture, out float a)) angle = a;
            }
            else if (connection.Name == "enable_in")
            {
                enabled = signal.value != "0";
            }
        }

        public override void Update(float deltaTime, Camera cam)
        {
            base.Update(deltaTime, cam);
            if (!enabled)
            {
                Send("distance_out", "0");
                Send("hit", "0");
                Send("x_out", "0");
                Send("y_out", "0");
                return;
            }

            timer -= deltaTime;
            if (timer > 0f) return;
            timer = Math.Max(0.02f, ScanInterval);
            Scan();
        }

        private void Scan()
        {
            Vector2 start = ConvertUnits.ToSimUnits(item.WorldPosition);
            double radians = angle * Math.PI / 180.0;
            Vector2 dir = new Vector2((float)Math.Cos(radians), (float)Math.Sin(radians));
            float rangeSim = ConvertUnits.ToSimUnits(Range);
            Vector2 end = start + dir * rangeSim;

            Body hit = Submarine.PickBody(start, end, null, Category.Cat8, ignoreSensors: true, customPredicate: null, allowInsideFixture: true);
            if (hit != null)
            {
                Vector2 hitPos = Submarine.LastPickedPosition;
                float distance = ConvertUnits.ToDisplayUnits(Vector2.Distance(start, hitPos));
                Vector2 rel = ConvertUnits.ToDisplayUnits(hitPos - start);
                Send("distance_out", distance.ToString("0.##", CultureInfo.InvariantCulture));
                Send("hit", "1");
                Send("x_out", rel.X.ToString("0.##", CultureInfo.InvariantCulture));
                Send("y_out", rel.Y.ToString("0.##", CultureInfo.InvariantCulture));
            }
            else
            {
                Send("distance_out", Range.ToString("0.##", CultureInfo.InvariantCulture));
                Send("hit", "0");
                Send("x_out", "0");
                Send("y_out", "0");
            }
        }

        private void Send(string connection, string value)
        {
            if (lastSent.TryGetValue(connection, out string prev) && prev == value) return;
            lastSent[connection] = value;
            item.SendSignal(value, connection);
        }
    }
}
