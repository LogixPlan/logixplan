// Devices in the scene the Toolbox can switch (the `io` request, PROTOCOL.md): any component with public Run and Stop
// methods - a conveyor belt, a turntable, a press. On: Run(speed) (a number given: that speed; else 0, the device's
// default) or Run(); off: Stop(). Its state from public Running / Speed properties, if it has them. Found by the
// object's name or path - the device's own object, one above it (a belt's parent) or below it. No reference to any
// device's code: what a device is, is its methods.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RobotMarket.RemoteControl.Unity
{
    public static class SceneDevices
    {
        const BindingFlags Public = BindingFlags.Public | BindingFlags.Instance;

        static MethodInfo RunMethod(Type t) =>
            t.GetMethods(Public).Where(m => m.Name == "Run").OrderByDescending(m => m.GetParameters().Length)
             .FirstOrDefault(m => m.GetParameters().Length == 0 ||
                                  (m.GetParameters().Length == 1 && IsNumber(m.GetParameters()[0].ParameterType)));

        static MethodInfo StopMethod(Type t) =>
            t.GetMethods(Public).FirstOrDefault(m => m.Name == "Stop" && m.GetParameters().Length == 0);

        static bool IsNumber(Type t) => t == typeof(float) || t == typeof(double) || t == typeof(int);

        static bool IsDevice(MonoBehaviour b) =>
            b != null && RunMethod(b.GetType()) != null && StopMethod(b.GetType()) != null;

        /// <summary>The device on `t`: on it, above it (a belt's parent), else below it; null if there is none.</summary>
        public static MonoBehaviour Find(Transform t)
        {
            if (t == null) return null;
            return t.GetComponents<MonoBehaviour>().FirstOrDefault(IsDevice)
                   ?? t.GetComponentsInParent<MonoBehaviour>(true).FirstOrDefault(IsDevice)
                   ?? t.GetComponentsInChildren<MonoBehaviour>(true).FirstOrDefault(IsDevice);
        }

        /// <summary>Every device in the scene (for `describe`).</summary>
        public static IEnumerable<MonoBehaviour> All(UnityEngine.SceneManagement.Scene scene) =>
            scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<MonoBehaviour>(true)).Where(IsDevice);

        /// <summary>Switch it: value true / "on" / a speed (> 0) runs it, false / "off" / 0 stops it. Its state.</summary>
        public static JObject Switch(MonoBehaviour device, JToken value)
        {
            double speed = 0;
            bool on;
            switch (value?.Type)
            {
                case JTokenType.Boolean: on = value.Value<bool>(); break;
                case JTokenType.Integer:
                case JTokenType.Float: speed = value.Value<double>(); on = speed > 0; break;
                case JTokenType.String:
                    var s = value.Value<string>().Trim().ToLowerInvariant();
                    on = s == "on" || s == "run" || s == "start" || s == "true";
                    break;
                default: on = true; break;
            }
            var type = device.GetType();
            if (on)
            {
                var run = RunMethod(type);
                var ps = run.GetParameters();
                run.Invoke(device, ps.Length == 0 ? null
                    : new object[] { Convert.ChangeType(speed, ps[0].ParameterType) });
            }
            else
                StopMethod(type).Invoke(device, null);
            return State(device);
        }

        /// <summary>{name, path, type, running, speed, forward} - running / speed if the device has those
        /// properties; forward: its object's forward axis in the scene's frame (the way a conveyor carries).</summary>
        public static JObject State(MonoBehaviour device)
        {
            var state = new JObject
            {
                ["name"] = device.name,
                ["path"] = SceneSnapshot.PathOf(device.transform),
                ["type"] = device.GetType().Name,
                ["kind"] = "device",
            };
            var running = device.GetType().GetProperty("Running", Public);
            if (running != null && running.PropertyType == typeof(bool))
                state["running"] = (bool)running.GetValue(device);
            var speed = device.GetType().GetProperty("Speed", Public);
            if (speed != null && IsNumber(speed.PropertyType))
                state["speed"] = Math.Round(Convert.ToDouble(speed.GetValue(device)), 3);
            // the way it moves things (a conveyor carries along its object's forward axis), in the scene's frame -
            // so things can be put down where it starts
            var f = ArticulationDescriber.ToRos(device.transform.forward);
            state["forward"] = new JArray(Math.Round(f.x, 4), Math.Round(f.y, 4), Math.Round(f.z, 4));
            return state;
        }
    }
}
