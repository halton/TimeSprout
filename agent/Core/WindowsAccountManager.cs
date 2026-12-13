using System.Runtime.InteropServices;
using System.Security.Principal;
using TimeSprout.Models;

namespace TimeSprout.Core;

public static class WindowsAccountManager
{
    private const uint FILTER_NORMAL_ACCOUNT = 0x0002;
    private const uint UF_ACCOUNTDISABLE = 0x0002;
    private const uint MAX_PREFERRED_LENGTH = 0xFFFFFFFF;
    private const int NERR_Success = 0;
    private const int ERROR_MEMBER_IN_ALIAS = 1378;
    private const int ERROR_NO_SUCH_MEMBER = 1377;

    private static readonly HashSet<string> SystemBuiltInUsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "Administrator", "DefaultAccount", "Guest", "WDAGUtilityAccount", "WsiAccount"
    };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct USER_INFO_0
    {
        public string? usri0_name;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct USER_INFO_23
    {
        public string? usri23_name;
        public string? usri23_full_name;
        public string? usri23_comment;
        public uint usri23_flags;
        public IntPtr usri23_user_sid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LOCALGROUP_MEMBERS_INFO_0
    {
        public IntPtr lgrmi0_sid;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetUserEnum(
        string? servername,
        uint level,
        uint filter,
        out IntPtr bufptr,
        uint prefmaxlen,
        out uint entriesread,
        out uint totalentries,
        ref uint resume_handle);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetUserGetInfo(
        string? servername,
        string username,
        uint level,
        out IntPtr bufptr);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetLocalGroupGetMembers(
        string? servername,
        string localgroupname,
        uint level,
        out IntPtr bufptr,
        uint prefmaxlen,
        out uint entriesread,
        out uint totalentries,
        ref IntPtr resumehandle);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetLocalGroupAddMembers(
        string? servername,
        string groupname,
        uint level,
        ref LOCALGROUP_MEMBERS_INFO_0 buf,
        uint totalentries);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetLocalGroupDelMembers(
        string? servername,
        string groupname,
        uint level,
        ref LOCALGROUP_MEMBERS_INFO_0 buf,
        uint totalentries);

    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr Buffer);

    public static List<WindowsUserInfo> GetInteractiveLocalUsers()
    {
        var result = new List<WindowsUserInfo>();
        var adminSids = GetLocalGroupMemberSids(WellKnownSidType.BuiltinAdministratorsSid);

        IntPtr buf = IntPtr.Zero;
        try
        {
            uint resume = 0;
            int status = NetUserEnum(null, 0, FILTER_NORMAL_ACCOUNT, out buf, MAX_PREFERRED_LENGTH, out uint read, out _, ref resume);
            if (status != NERR_Success || buf == IntPtr.Zero) return result;

            int itemSize = Marshal.SizeOf<USER_INFO_0>();
            for (int i = 0; i < read; i++)
            {
                var u0 = Marshal.PtrToStructure<USER_INFO_0>(IntPtr.Add(buf, i * itemSize));
                if (string.IsNullOrWhiteSpace(u0.usri0_name)) continue;
                if (SystemBuiltInUsers.Contains(u0.usri0_name)) continue;

                IntPtr infoBuf = IntPtr.Zero;
                try
                {
                    int infoStatus = NetUserGetInfo(null, u0.usri0_name, 23, out infoBuf);
                    if (infoStatus != NERR_Success || infoBuf == IntPtr.Zero) continue;

                    var u23 = Marshal.PtrToStructure<USER_INFO_23>(infoBuf);
                    if ((u23.usri23_flags & UF_ACCOUNTDISABLE) != 0) continue;
                    if (u23.usri23_user_sid == IntPtr.Zero) continue;

                    string sidVal = new SecurityIdentifier(u23.usri23_user_sid).Value;
                    result.Add(new WindowsUserInfo
                    {
                        Sid = sidVal,
                        Name = u23.usri23_name ?? u0.usri0_name,
                        FullName = u23.usri23_full_name ?? "",
                        IsAdmin = adminSids.Contains(sidVal)
                    });
                }
                finally
                {
                    if (infoBuf != IntPtr.Zero) NetApiBufferFree(infoBuf);
                }
            }
        }
        catch
        {
        }
        finally
        {
            if (buf != IntPtr.Zero) NetApiBufferFree(buf);
        }

        return result.OrderBy(u => u.IsAdmin).ThenBy(u => u.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static (bool Success, string Message) SetAccountStandardOrAdmin(string targetSid, bool makeStandardUser)
    {
        try
        {
            var sidObj = new SecurityIdentifier(targetSid);
            byte[] sidBytes = new byte[sidObj.BinaryLength];
            sidObj.GetBinaryForm(sidBytes, 0);

            string usersGroupName = ResolveLocalGroupName(WellKnownSidType.BuiltinUsersSid, "Users");
            string adminsGroupName = ResolveLocalGroupName(WellKnownSidType.BuiltinAdministratorsSid, "Administrators");

            if (makeStandardUser)
            {
                var allUsers = GetInteractiveLocalUsers();
                int otherEnabledAdmins = allUsers.Count(u => u.IsAdmin && !string.Equals(u.Sid, targetSid, StringComparison.OrdinalIgnoreCase));
                if (otherEnabledAdmins == 0)
                {
                    return (false, "安全保护：该账户是当前唯一启用的管理员，不能降级为标准用户");
                }

                IntPtr sidPtr = Marshal.AllocHGlobal(sidBytes.Length);
                try
                {
                    Marshal.Copy(sidBytes, 0, sidPtr, sidBytes.Length);
                    var memberInfo = new LOCALGROUP_MEMBERS_INFO_0 { lgrmi0_sid = sidPtr };

                    int addRes = NetLocalGroupAddMembers(null, usersGroupName, 0, ref memberInfo, 1);
                    if (addRes is not NERR_Success and not ERROR_MEMBER_IN_ALIAS)
                    {
                        return (false, $"加入标准用户组失败 (Win32={addRes})");
                    }

                    int delRes = NetLocalGroupDelMembers(null, adminsGroupName, 0, ref memberInfo, 1);
                    if (delRes is not NERR_Success and not ERROR_NO_SUCH_MEMBER)
                    {
                        return (false, $"移出管理员组失败 (Win32={delRes})");
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(sidPtr);
                }

                return (true, "已安全设为标准用户（防绕过保护已生效）");
            }
            else
            {
                IntPtr sidPtr = Marshal.AllocHGlobal(sidBytes.Length);
                try
                {
                    Marshal.Copy(sidBytes, 0, sidPtr, sidBytes.Length);
                    var memberInfo = new LOCALGROUP_MEMBERS_INFO_0 { lgrmi0_sid = sidPtr };
                    int addRes = NetLocalGroupAddMembers(null, adminsGroupName, 0, ref memberInfo, 1);
                    if (addRes is not NERR_Success and not ERROR_MEMBER_IN_ALIAS)
                    {
                        return (false, $"加入管理员组失败 (Win32={addRes})");
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(sidPtr);
                }

                return (true, "已设为管理员账户");
            }
        }
        catch (Exception ex)
        {
            return (false, $"切换账户权限失败：{ex.Message}");
        }
    }

    private static HashSet<string> GetLocalGroupMemberSids(WellKnownSidType groupType)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string groupName = ResolveLocalGroupName(groupType, groupType == WellKnownSidType.BuiltinAdministratorsSid ? "Administrators" : "Users");

        IntPtr buf = IntPtr.Zero;
        try
        {
            IntPtr resume = IntPtr.Zero;
            int status = NetLocalGroupGetMembers(null, groupName, 0, out buf, MAX_PREFERRED_LENGTH, out uint read, out _, ref resume);
            if (status != NERR_Success || buf == IntPtr.Zero) return set;

            int structSize = Marshal.SizeOf<LOCALGROUP_MEMBERS_INFO_0>();
            for (int i = 0; i < read; i++)
            {
                var info = Marshal.PtrToStructure<LOCALGROUP_MEMBERS_INFO_0>(IntPtr.Add(buf, i * structSize));
                if (info.lgrmi0_sid != IntPtr.Zero)
                {
                    set.Add(new SecurityIdentifier(info.lgrmi0_sid).Value);
                }
            }
        }
        catch
        {
        }
        finally
        {
            if (buf != IntPtr.Zero) NetApiBufferFree(buf);
        }

        return set;
    }

    private static string ResolveLocalGroupName(WellKnownSidType sidType, string fallback)
    {
        try
        {
            var sid = new SecurityIdentifier(sidType, null);
            var nt = (NTAccount)sid.Translate(typeof(NTAccount));
            int slash = nt.Value.IndexOf('\\');
            return slash >= 0 ? nt.Value[(slash + 1)..] : nt.Value;
        }
        catch
        {
            return fallback;
        }
    }
}
