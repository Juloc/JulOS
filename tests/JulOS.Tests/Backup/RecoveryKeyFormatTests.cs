using System.Text;
using Base.Web.Backup;
using JulOS.Backup;

namespace JulOS.Tests.Backup;

/// <summary>The recovery key is the base's (<see cref="RecoveryKey"/>); what stays here is JulOS's file format and the proof that the old files still open (decision 134).</summary>
public class RecoveryKeyFormatTests
{
    [Fact]
    public void The_format_of_JulOS_is_the_one_the_old_code_wrote()
    {
        Assert.Equal("JULOS-KEY-WRAP 1", BackupRules.WrapFormat.Header);
        Assert.Equal("julos-key-wrap-v1", BackupRules.WrapFormat.Info);
    }

    [Fact]
    public void A_wrapped_key_made_by_the_old_code_opens_with_the_base_part_and_its_made_up_recovery_key()
    {
        var recovery = RecoveryKey.Parse(Fixtures.Text(Fixtures.OldRecoveryKey));
        Assert.NotNull(recovery);
        var wrapped = RecoveryKey.FromFile(Fixtures.Bytes(Fixtures.OldWrapped), BackupRules.WrapFormat);
        Assert.NotNull(wrapped);
        var secret = RecoveryKey.Unwrap(wrapped, recovery, BackupRules.WrapFormat);
        Assert.NotNull(secret);
        Assert.Equal(Fixtures.SecretKey, Convert.ToBase64String(secret));
        Assert.Null(RecoveryKey.Unwrap(wrapped, RecoveryKey.New(), BackupRules.WrapFormat));          // another recovery key does not open it
    }

    [Fact]
    public void The_base_part_writes_the_same_file_the_old_code_wrote_so_the_old_reader_would_have_read_it()
    {
        // The two directions of the same format: the header line and the Base64 of nonce, tag and cipher text; a file of ours has exactly the shape of the fixture.
        var old = Encoding.ASCII.GetString(Fixtures.Bytes(Fixtures.OldWrapped)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var fresh = Encoding.ASCII.GetString(RecoveryKey.ToFile(RecoveryKey.Wrap(Convert.FromBase64String(Fixtures.SecretKey), RecoveryKey.New(), BackupRules.WrapFormat), BackupRules.WrapFormat)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(old[0], fresh[0]);
        Assert.Equal(Convert.FromBase64String(old[1]).Length, Convert.FromBase64String(fresh[1]).Length);
    }
}
