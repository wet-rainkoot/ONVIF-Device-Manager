using System.Collections.Generic;
using System.Net;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using odm.ui.core;

namespace odm.tests
{
    /// <summary>
    /// The login a camera accepted last time is tried first on the next refresh.
    /// </summary>
    [TestClass]
    public class CredentialOrderTests
    {
        static List<NetworkCredential> Stored()
        {
            return new List<NetworkCredential> {
                new NetworkCredential("admin", "one"),
                new NetworkCredential("admin", "two"),
                new NetworkCredential("viewer", "three"),
                null // anonymous fallback, always last
            };
        }

        static string[] Passwords(List<NetworkCredential> creds)
        {
            return creds.ConvertAll(c => c == null ? "<anonymous>" : c.Password).ToArray();
        }

        [TestMethod]
        public void PreferFirst_MovesMatchingLoginToFront_KeepsRestInOrder()
        {
            var result = CredentialOrder.PreferFirst(Stored(), new NetworkCredential("viewer", "three"));

            CollectionAssert.AreEqual(new[] { "three", "one", "two", "<anonymous>" }, Passwords(result));
        }

        [TestMethod]
        public void PreferFirst_SameUserDifferentPassword_MatchesOnlyExactPair()
        {
            var result = CredentialOrder.PreferFirst(Stored(), new NetworkCredential("admin", "two"));

            CollectionAssert.AreEqual(new[] { "two", "one", "three", "<anonymous>" }, Passwords(result));
        }

        [TestMethod]
        public void PreferFirst_LoginNoLongerStored_IsNotAdded()
        {
            var result = CredentialOrder.PreferFirst(Stored(), new NetworkCredential("admin", "removed"));

            CollectionAssert.AreEqual(new[] { "one", "two", "three", "<anonymous>" }, Passwords(result));
        }

        [TestMethod]
        public void PreferFirst_NullPreferred_LeavesOrderUnchanged()
        {
            var result = CredentialOrder.PreferFirst(Stored(), null);

            CollectionAssert.AreEqual(new[] { "one", "two", "three", "<anonymous>" }, Passwords(result));
        }

        [TestMethod]
        public void PreferFirst_DoesNotModifyInputList()
        {
            var input = Stored();
            CredentialOrder.PreferFirst(input, new NetworkCredential("viewer", "three"));

            CollectionAssert.AreEqual(new[] { "one", "two", "three", "<anonymous>" }, Passwords(input));
        }
    }
}
