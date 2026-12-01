#include "SofaReaderAccess.h"

namespace
{
    // Instantiating PrivateMember<Tag, &Class::member> explicitly is allowed even though the
    // member is private, and defines Get(Tag), which returns the member pointer.
    template <typename Tag, typename Tag::Type Member>
    struct PrivateMember
    {
        friend typename Tag::Type Get (Tag) { return Member; }
    };

    struct ReadFIRDataTypeTag
    {
        using Type = SofaReaderAccess::ReadFIRDataTypeMethod;
        friend Type Get (ReadFIRDataTypeTag);
    };

    struct ReadDirectivityDataTypeTag
    {
        using Type = SofaReaderAccess::ReadDirectivityDataTypeMethod;
        friend Type Get (ReadDirectivityDataTypeTag);
    };

    template struct PrivateMember<ReadFIRDataTypeTag, &BRTReaders::CSOFAReader::ReadFromSofaFIRDataType>;
    template struct PrivateMember<ReadDirectivityDataTypeTag, &BRTReaders::CSOFAReader::ReadFromSofaDirectivityDataType>;
}

SofaReaderAccess::ReadFIRDataTypeMethod SofaReaderAccess::ReadFromSofaFIRDataType()
{
    return Get (ReadFIRDataTypeTag {});
}

SofaReaderAccess::ReadDirectivityDataTypeMethod SofaReaderAccess::ReadFromSofaDirectivityDataType()
{
    return Get (ReadDirectivityDataTypeTag {});
}
