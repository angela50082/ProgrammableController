using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Plugins;

namespace ProgrammableController
{
    public sealed class PLCPlugin : IBarotraumaPlugin
    {
        private static readonly IDebugConsole Console = PluginServiceProvider.GetService<IDebugConsole>();
        private static readonly IItemComponentRegistrar Registrar = PluginServiceProvider.GetService<IItemComponentRegistrar>();

        public void Init()
        {
            Registrar.RegisterItemComponent<PLCComponent>();
            Registrar.RegisterItemComponent<RadarComponent>();
            Registrar.RegisterItemComponent<WaypointMapComponent>();
            Registrar.RegisterItemComponent<ObstacleSonarComponent>();
            Registrar.RegisterItemComponent<PositionSensorComponent>();
            Console.RegisterCommand("plc", "PLC dev commands: plc list | plc get <n> | plc set <n> <program>", CommandFlags.None, OnCommand);
        }

        public void OnContentLoaded() { }

        public void Dispose()
        {
            Console.DeregisterCommand("plc");
        }

        private static void OnCommand(string[] args)
        {
            List<PLCComponent> all = Item.ItemList
                .Select(it => it.GetComponent<PLCComponent>())
                .Where(c => c != null)
                .ToList();

            if (args.Length == 0 || args[0] == "list")
            {
                Console.NewMessage($"PLC: {all.Count} unit(s)");
                for (int i = 0; i < all.Count; i++)
                {
                    Console.NewMessage($"[{i}] {all[i].Item.Name} (id {all[i].Item.ID})");
                }
                return;
            }

            if (args.Length < 2 || !int.TryParse(args[1], out int index) || index < 0 || index >= all.Count)
            {
                Console.NewMessage("Usage: plc list | plc get <n> | plc set <n> <program>");
                return;
            }

            PLCComponent plc = all[index];
            if (args[0] == "get")
            {
                Console.NewMessage(plc.Program ?? "(empty)");
                string err = plc.GetCompileError();
                if (!string.IsNullOrEmpty(err)) Console.NewMessage("ERROR: " + err);
                return;
            }

            if (args[0] == "set")
            {
                string program = string.Join(" ", args.Skip(2));
                plc.Program = program;
                Console.NewMessage($"PLC [{index}] program set ({program.Length} chars)");
            }
        }
    }
}
