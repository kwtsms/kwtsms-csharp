using System;
using Xunit;
using KwtSMS;

namespace KwtSMS.Tests
{
    /// <summary>
    /// KWTSMS_TEST_MODE parsing in FromEnv: 1, true, yes, on (any case, spaces ignored) = test mode.
    /// </summary>
    public class EnvTestModeTests
    {
        private static bool Parse(string value)
        {
            var saved = Environment.GetEnvironmentVariable("KWTSMS_TEST_MODE");
            try
            {
                Environment.SetEnvironmentVariable("KWTSMS_TEST_MODE", value);
                // Missing env file path: only process variables are read.
                return KwtSmsClient.FromEnv("no-such-file.env").TestMode;
            }
            finally
            {
                Environment.SetEnvironmentVariable("KWTSMS_TEST_MODE", saved);
            }
        }

        [Theory]
        [InlineData("1")]
        [InlineData("true")]
        [InlineData("yes")]
        [InlineData("on")]
        [InlineData("Yes")]
        [InlineData(" TRUE ")]
        public void FromEnv_TestModeOn(string value) => Assert.True(Parse(value));

        [Theory]
        [InlineData("no")]
        [InlineData("0")]
        [InlineData("off")]
        [InlineData("")]
        public void FromEnv_TestModeOff(string value) => Assert.False(Parse(value));
    }
}
