namespace FolderTrail.Core;

public enum ReparseKind
{
    None,
    CloudSynced,
    CloudPlaceholder,
    UnsupportedLink
}

public static class CloudPolicy
{
    public const uint AttributeDirectory = 0x00000010u;
    public const uint AttributeReparsePoint = 0x00000400u;
    public const uint AttributeOffline = 0x00001000u;
    public const uint AttributeRecallOnOpen = 0x00040000u;
    public const uint AttributePinned = 0x00080000u;
    public const uint AttributeUnpinned = 0x00100000u;
    public const uint AttributeRecallOnDataAccess = 0x00400000u;

    public const uint ReparseTagMountPoint = 0xA0000003u;
    public const uint ReparseTagSymlink = 0xA000000Cu;
    public const uint ReparseTagCloudBase = 0x9000001Au;
    public const uint ReparseTagCloudMask = 0xFFFF0FFFu;
    public const uint ReparseTagOneDrive = 0x80000021u;

    public static bool IsCloudReparseTag(uint reparseTag)
        => (reparseTag & ReparseTagCloudMask) == ReparseTagCloudBase || reparseTag == ReparseTagOneDrive;

    public static bool IsCloudPlaceholderAttributes(uint attributes, bool isDirectory)
    {
        bool offlineOrRecall = (attributes & (AttributeOffline | AttributeRecallOnDataAccess)) != 0;
        if (isDirectory) return offlineOrRecall;
        return offlineOrRecall;
    }

    public static ReparseKind Classify(uint attributes, uint reparseTag, bool isDirectory)
    {
        if ((attributes & AttributeReparsePoint) == 0)
            return IsCloudPlaceholderAttributes(attributes, isDirectory) ? ReparseKind.CloudPlaceholder : ReparseKind.None;

        if (!IsCloudReparseTag(reparseTag))
            return ReparseKind.UnsupportedLink;

        return IsCloudPlaceholderAttributes(attributes, isDirectory)
            ? ReparseKind.CloudPlaceholder
            : ReparseKind.CloudSynced;
    }
}
