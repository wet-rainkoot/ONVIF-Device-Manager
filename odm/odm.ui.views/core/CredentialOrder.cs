using System;
using System.Collections.Generic;
using System.Net;

namespace odm.ui.core
{
    /// <summary>
    /// Orders the stored logins tried against a camera.
    /// </summary>
    public static class CredentialOrder
    {
        /// <summary>
        /// Returns <paramref name="creds"/> with the entry matching <paramref name="preferred"/>
        /// (same user name and password) moved to the front, the rest in their original order.
        /// A preferred login that is no longer in the list is ignored, so a login the user
        /// removed is never tried. A null (anonymous) preferred login changes nothing.
        /// </summary>
        public static List<NetworkCredential> PreferFirst(List<NetworkCredential> creds, NetworkCredential preferred)
        {
            var result = new List<NetworkCredential>(creds);
            if (preferred == null)
                return result;
            int index = result.FindIndex(c => SameLogin(c, preferred));
            if (index > 0)
            {
                var match = result[index];
                result.RemoveAt(index);
                result.Insert(0, match);
            }
            return result;
        }

        /// <summary>True when both are the same named login; anonymous (null) matches nothing.</summary>
        public static bool SameLogin(NetworkCredential a, NetworkCredential b)
        {
            if (a == null || b == null)
                return false;
            return string.Equals(a.UserName, b.UserName, StringComparison.Ordinal)
                && string.Equals(a.Password, b.Password, StringComparison.Ordinal);
        }
    }
}
