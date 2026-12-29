namespace MetroTunes.Core
{
    /// <summary>
    /// The Google client built into the app. The file with it is not in git; without that file, users enter
    /// their own to sign in. The app works without signing in.
    /// </summary>
    internal static partial class GoogleClient
    {
        public static readonly string Id;
        public static readonly string Secret;

        public static bool Exists => Id.Length > 0 && Secret.Length > 0;

        static GoogleClient()
        {
            string id = "", secret = "";
            Fill(ref id, ref secret);
            Id = (id ?? "").Trim();
            Secret = (secret ?? "").Trim();
        }

        static partial void Fill(ref string id, ref string secret);
    }
}