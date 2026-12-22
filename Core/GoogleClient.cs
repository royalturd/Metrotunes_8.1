namespace MetroTunes.Core
{
    /// <summary>
    /// A Google OAuth client built into the app. Release builds ship without one (Fill is never
    /// implemented), so Id and Secret are empty and users who want to sign in enter their own
    /// client on the sign-in page. The app works without signing in.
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