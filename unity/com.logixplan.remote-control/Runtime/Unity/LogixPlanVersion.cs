// The version of the LogixPlan package in this Unity project (package.json's), for the robot's hello (the Toolbox lists it in its About
// dialog) and LogixPlan > About LogixPlan... In the Editor it is read from the package; a built player has no Package Manager, so it
// says Fallback, which tests/test_versions.py keeps equal to package.json's.

namespace RobotMarket.RemoteControl.Unity
{
    public static class LogixPlanVersion
    {
        public const string Fallback = "0.5.2";
        static string _package;

        public static string Package
        {
            get
            {
                if (_package == null) _package = Read();
                return _package;
            }
        }

        static string Read()
        {
#if UNITY_EDITOR
            try
            {
                var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(LogixPlanVersion).Assembly);
                if (info != null && !string.IsNullOrEmpty(info.version)) return info.version;
            }
            catch (System.Exception) { }
#endif
            return Fallback;
        }
    }
}
