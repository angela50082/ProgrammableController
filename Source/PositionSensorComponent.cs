using System;
using System.Collections.Generic;
using System.Globalization;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace ProgrammableController
{
    /// <summary>定位器：输出所在潜艇的世界坐标和朝向（不需要导航终端）。</summary>
    public sealed class PositionSensorComponent : ItemComponent
    {
        [Editable]
        [Serialize(0.1f, IsPropertySaveable.Yes, "Update interval in seconds.")]
        public float UpdateInterval { get; set; }

        private float timer;
        private readonly Dictionary<string, string> lastSent = new Dictionary<string, string>();

        public PositionSensorComponent(Item item, ContentXElement element) : base(item, element)
        {
            IsActive = true;
        }

        public override void Update(float deltaTime, Camera cam)
        {
            base.Update(deltaTime, cam);
            timer -= deltaTime;
            if (timer > 0f) return;
            timer = Math.Max(0.02f, UpdateInterval);

            Submarine sub = item.Submarine;
            if (sub == null)
            {
                Send("x_out", "0");
                Send("y_out", "0");
                return;
            }

            float x = sub.WorldPosition.X * Physics.DisplayToRealWorldRatio;
            float y = sub.RealWorldDepth;
            Send("x_out", x.ToString("0.##", CultureInfo.InvariantCulture));
            Send("y_out", y.ToString("0.##", CultureInfo.InvariantCulture));
        }

        private void Send(string connection, string value)
        {
            if (lastSent.TryGetValue(connection, out string prev) && prev == value) return;
            lastSent[connection] = value;
            item.SendSignal(value, connection);
        }
    }
}
