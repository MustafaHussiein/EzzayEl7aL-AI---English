using System.Net;
using System.Text.RegularExpressions;

namespace EzzayEl7aL.PageModels
{
    public class IPAddressValidationBehavior : Behavior<Entry>
    {
        protected override void OnAttachedTo(Entry entry)
        {
            entry.TextChanged += OnEntryTextChanged;
            base.OnAttachedTo(entry);
        }

        protected override void OnDetachingFrom(Entry entry)
        {
            entry.TextChanged -= OnEntryTextChanged;
            base.OnDetachingFrom(entry);
        }

        private void OnEntryTextChanged(object sender, TextChangedEventArgs e)
        {
            var entry = (Entry)sender;
            var newText = e.NewTextValue;

            if (string.IsNullOrEmpty(newText))
                return;

            // Allow digits, dots, and basic IP format
            if (!Regex.IsMatch(newText, @"^[0-9.]*$"))
            {
                entry.Text = e.OldTextValue;
                return;
            }

            // Prevent multiple consecutive dots
            if (newText.Contains(".."))
            {
                entry.Text = e.OldTextValue;
                return;
            }

            // Prevent starting with a dot
            if (newText.StartsWith("."))
            {
                entry.Text = e.OldTextValue;
                return;
            }

            // Prevent more than 3 dots
            if (newText.Count(c => c == '.') > 3)
            {
                entry.Text = e.OldTextValue;
                return;
            }

            // Check each octet doesn't exceed 255
            var parts = newText.Split('.');
            foreach (var part in parts)
            {
                if (!string.IsNullOrEmpty(part))
                {
                    if (int.TryParse(part, out int value))
                    {
                        if (value > 255)
                        {
                            entry.Text = e.OldTextValue;
                            return;
                        }
                    }
                }
            }

            // Prevent octets from having leading zeros (except single 0)
            foreach (var part in parts)
            {
                if (part.Length > 1 && part.StartsWith("0"))
                {
                    entry.Text = e.OldTextValue;
                    return;
                }
            }
        }
    }

    public static class IPValidator
    {
        public static bool IsValidIPAddress(string ipAddress)
        {
            if (string.IsNullOrWhiteSpace(ipAddress))
                return false;

            // Try parsing with .NET's IPAddress class
            if (IPAddress.TryParse(ipAddress, out IPAddress address))
            {
                // Ensure it's IPv4
                return address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;
            }

            return false;
        }

        public static string GetIPValidationMessage(string ipAddress)
        {
            if (string.IsNullOrWhiteSpace(ipAddress))
                return "";

            if (IsValidIPAddress(ipAddress))
                return "✅ Valid IP Address";

            // Provide specific feedback
            if (ipAddress.Count(c => c == '.') != 3)
                return "❌ IP must have 4 parts separated by dots";

            var parts = ipAddress.Split('.');
            if (parts.Any(p => string.IsNullOrEmpty(p)))
                return "❌ All IP parts must have values";

            if (parts.Any(p => !int.TryParse(p, out _)))
                return "❌ All IP parts must be numbers";

            if (parts.Any(p => int.Parse(p) > 255))
                return "❌ IP parts must be 0-255";

            return "❌ Invalid IP format";
        }
    }
}