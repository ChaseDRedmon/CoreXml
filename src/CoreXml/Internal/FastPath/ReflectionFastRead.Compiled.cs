using System.Buffers;
using System.Buffers.Text;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using CoreXml.Internal.Platform;

namespace CoreXml.Internal;

internal static partial class ReflectionFastRead
{
    // -------------------------------------------------------------------------
    // JIT-Only DynamicMethod Compiled Object Reader
    // -------------------------------------------------------------------------

    internal const int CompilationUncompiled = 0;
    internal const int CompilationInProgress = 1;
    internal const int CompilationCompleted = 2;

    private static readonly Lock s_compileLock = new();

    private static readonly MethodInfo s_nextTag = typeof(FastXmlReader).GetMethod(nameof(FastXmlReader.NextTag))!;
    private static readonly MethodInfo s_getIsSelfClosing = typeof(FastXmlReader).GetProperty(nameof(FastXmlReader.IsSelfClosing))!.GetMethod!;
    private static readonly MethodInfo s_getHasAttributes = typeof(FastXmlReader).GetProperty(nameof(FastXmlReader.HasAttributes))!.GetMethod!;
    private static readonly MethodInfo s_getAttributeStart = typeof(FastXmlReader).GetProperty(nameof(FastXmlReader.AttributeStart), BindingFlags.NonPublic | BindingFlags.Instance)!.GetMethod!;
    private static readonly MethodInfo s_tryReadNextUnqualifiedAttr = typeof(FastXmlReader).GetMethod(nameof(FastXmlReader.TryReadNextUnqualifiedAttribute), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly MethodInfo s_getStructuralError = typeof(FastXmlReader).GetProperty(nameof(FastXmlReader.StructuralError))!.GetMethod!;
    private static readonly MethodInfo s_tryResolveElementTag = typeof(FastXmlReader).GetMethod(nameof(FastXmlReader.TryResolveElementTag), BindingFlags.Public | BindingFlags.Instance)!;
    private static readonly MethodInfo s_trySkipElement = typeof(FastXmlReader).GetMethod(nameof(FastXmlReader.TrySkipElement))!;
    private static readonly MethodInfo s_hasDisallowedRoutineElemAttrs = typeof(FastXmlReader).GetMethod(nameof(FastXmlReader.HasDisallowedRoutineElementAttributes), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly MethodInfo s_hasDisallowedObjPrefixedAttrs = typeof(FastXmlReader).GetMethod(nameof(FastXmlReader.HasDisallowedObjectPrefixedAttributes), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly MethodInfo s_hasDisallowedPrefixedAttr = typeof(FastXmlReader).GetMethod(nameof(FastXmlReader.HasDisallowedPrefixedAttribute), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly MethodInfo s_hasDisallowedExplicitEmptyAttrs = typeof(ReflectionFastRead).GetMethod(nameof(HasDisallowedExplicitEmptyAttributes), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly FieldInfo s_disallowUnmappedField = typeof(FastXmlReader).GetField(nameof(FastXmlReader.DisallowUnmappedOptions), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo s_ignoreCaseField = typeof(FastXmlReader).GetField(nameof(FastXmlReader.PropertyNameCaseInsensitive), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo s_respectNullableField = typeof(FastXmlReader).GetField(nameof(FastXmlReader.RespectNullableAnnotations), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo s_applyDefaultsField = typeof(FastXmlReader).GetField(nameof(FastXmlReader.ApplyDefaultValuesOnRead), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo s_respectReqCtorField = typeof(FastXmlReader).GetField(nameof(FastXmlReader.RespectRequiredConstructorParameters), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly MethodInfo s_getDefaultValueAt = typeof(ReflectionFastRead).GetMethod(nameof(GetDefaultValueAt), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_spanEqualsTag = typeof(ReflectionFastRead).GetMethod(nameof(SpanEqualsTag), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_isAsciiSpan = typeof(ReflectionFastRead).GetMethod(nameof(IsAsciiSpan), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_matchAttrIgnoreCase = typeof(ReflectionFastRead).GetMethod(nameof(MatchAttributeIndexIgnoreCase), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_matchElemIgnoreCase = typeof(ReflectionFastRead).GetMethod(nameof(MatchElementIndexIgnoreCase), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_tryCaptureLeafConverter = typeof(ReflectionFastRead).GetMethod(nameof(TryCaptureLeafConverterElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_applyDefaultsHelper = typeof(ReflectionFastRead).GetMethod(nameof(ApplyDefaultsHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_spanIsEmpty = typeof(ReadOnlySpan<byte>).GetProperty(nameof(ReadOnlySpan<byte>.IsEmpty))!.GetMethod!;
    private static readonly MethodInfo s_spanLength = typeof(ReadOnlySpan<byte>).GetProperty(nameof(ReadOnlySpan<byte>.Length))!.GetMethod!;
    private static readonly MethodInfo s_nsEquals = typeof(ReflectionFastRead).GetMethod(nameof(NamespaceEquals), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_parseStringAttr = typeof(ReflectionFastRead).GetMethod(nameof(TryParseStringAttr), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_parseByteArrayAttr = typeof(ReflectionFastRead).GetMethod(nameof(TryParseByteArrayAttr), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_parseUriAttr = typeof(ReflectionFastRead).GetMethod(nameof(TryParseUriAttr), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_parseVersionAttr = typeof(ReflectionFastRead).GetMethod(nameof(TryParseVersionAttr), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_parseIPAddressAttr = typeof(ReflectionFastRead).GetMethod(nameof(TryParseIPAddressAttr), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_parseIPEndPointAttr = typeof(ReflectionFastRead).GetMethod(nameof(TryParseIPEndPointAttr), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_parseTimeZoneInfoAttr = typeof(ReflectionFastRead).GetMethod(nameof(TryParseTimeZoneInfoAttr), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_parseCultureInfoAttr = typeof(ReflectionFastRead).GetMethod(nameof(TryParseCultureInfoAttr), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_parseQualifiedNameAttr = typeof(ReflectionFastRead).GetMethod(nameof(TryParseQualifiedNameAttr), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_parseExpandedNameAttr = typeof(ReflectionFastRead).GetMethod(nameof(TryParseExpandedNameAttr), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_parseScalarAttr = typeof(ReflectionFastRead).GetMethod(nameof(TryParseScalarAttr), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_parseNullableScalarAttr = typeof(ReflectionFastRead).GetMethod(nameof(TryParseNullableScalarAttr), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_parseDataContractEnumAttr = typeof(ReflectionFastRead).GetMethod(nameof(TryParseDataContractEnumAttr), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_parseNullableDataContractEnumAttr = typeof(ReflectionFastRead).GetMethod(nameof(TryParseNullableDataContractEnumAttr), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readTextPropHelper = typeof(ReflectionFastRead).GetMethod(nameof(ReadTextPropFromPlanHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readStringTextValue = typeof(ReflectionFastRead).GetMethod(nameof(TryReadStringTextPropValue), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readBoxedTextValue = typeof(ReflectionFastRead).GetMethod(nameof(TryReadTextPropBoxedFromPlanHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly FieldInfo s_paramDefaultsField = typeof(FastReadPlan).GetField(nameof(FastReadPlan.ParamDefaults), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly MethodInfo s_readStringElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadStringElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readBoolElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadBoolElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readByteElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadByteElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readSByteElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadSByteElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readInt16Elem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadInt16Elem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUInt16Elem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUInt16Elem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readInt32Elem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadInt32Elem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUInt32Elem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUInt32Elem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readInt64Elem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadInt64Elem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUInt64Elem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUInt64Elem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readDoubleElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadDoubleElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readSingleElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadSingleElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readDecimalElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadDecimalElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readDateTimeElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadDateTimeElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readDateTimeOffsetElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadDateTimeOffsetElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readDcDateTimeOffsetElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadDataContractDateTimeOffsetElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readTimeSpanElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadTimeSpanElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readGuidElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadGuidElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readByteArrayElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadByteArrayElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readCharElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadCharElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readHalfElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadHalfElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readInt128Elem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadInt128Elem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUInt128Elem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUInt128Elem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readDateOnlyElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadDateOnlyElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readTimeOnlyElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadTimeOnlyElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readHexBinaryElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadHexBinaryElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readMemoryByteElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadMemoryByteElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readReadOnlyMemoryByteElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadReadOnlyMemoryByteElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUriElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUriElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readVersionElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadVersionElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readBigIntegerElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadBigIntegerElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readRuneElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadRuneElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readIPAddressElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadIPAddressElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readIPNetworkElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadIPNetworkElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readIPEndPointElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadIPEndPointElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readTimeZoneInfoElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadTimeZoneInfoElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readCultureInfoElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadCultureInfoElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readComplexElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadComplexElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readArraySegmentByteElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadArraySegmentByteElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readQualifiedNameElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadQualifiedNameElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readExpandedNameElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadExpandedNameElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readEnumElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadEnumElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readExtendedEnumElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadExtendedEnumElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readDataContractEnumElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadDataContractEnumElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readExtendedNumericElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadExtendedNumericElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNullableScalarElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNullableScalarElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNullableDataContractEnumElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNullableDataContractEnumElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNullableDcDateTimeOffsetElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNullableDataContractDateTimeOffsetElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readStringArrayElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadStringArrayElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readStringListElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadStringListElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readByteArrayArrayElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadByteArrayArrayElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readByteArrayListElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadByteArrayListElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUriArrayElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUriArrayElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUriListElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUriListElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readVersionArrayElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadVersionArrayElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readVersionListElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadVersionListElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readRefScalarArrayElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadRefScalarArrayElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readRefScalarListElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadRefScalarListElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readScalarArrayElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadScalarArrayElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readScalarListElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadScalarListElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readDataContractEnumArrayElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadDataContractEnumArrayElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readDataContractEnumListElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadDataContractEnumListElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readDcDateTimeOffsetArrayElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadDataContractDateTimeOffsetArrayElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readDcDateTimeOffsetListElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadDataContractDateTimeOffsetListElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNullableScalarArrayElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNullableScalarArrayElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNullableScalarListElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNullableScalarListElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNullableDataContractEnumArrayElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNullableDataContractEnumArrayElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNullableDataContractEnumListElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNullableDataContractEnumListElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNullableDcDateTimeOffsetArrayElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNullableDataContractDateTimeOffsetArrayElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNullableDcDateTimeOffsetListElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNullableDataContractDateTimeOffsetListElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNestedElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNestedElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNestedStructElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNestedStructElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNestedNullableStructElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNestedNullableStructElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNestedListElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNestedListElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNestedStructListElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNestedStructListElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNestedNullableStructListElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNestedNullableStructListElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNestedArrayElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNestedArrayElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNestedStructArrayElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNestedStructArrayElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNestedNullableStructArrayElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNestedNullableStructArrayElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_wrapObjectModelCollectionOrNull = typeof(ReflectionFastRead).GetMethod(nameof(WrapObjectModelCollectionOrNull), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_wrapHashSetOrNull = typeof(ReflectionFastRead).GetMethod(nameof(WrapHashSetOrNull), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_wrapImmutableArray = typeof(ReflectionFastRead).GetMethod(nameof(WrapImmutableArray), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUnwrappedStringItem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUnwrappedStringItem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUnwrappedByteArrayItem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUnwrappedByteArrayItem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUnwrappedUriItem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUnwrappedUriItem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUnwrappedVersionItem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUnwrappedVersionItem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUnwrappedRefScalarItem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUnwrappedRefScalarItem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUnwrappedScalarItem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUnwrappedScalarItem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUnwrappedDataContractEnumItem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUnwrappedDataContractEnumItem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUnwrappedDcDateTimeOffsetItem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUnwrappedDataContractDateTimeOffsetItem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUnwrappedNullableScalarItem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUnwrappedNullableScalarItem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUnwrappedNullableDataContractEnumItem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUnwrappedNullableDataContractEnumItem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUnwrappedNullableDcDateTimeOffsetItem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUnwrappedNullableDataContractDateTimeOffsetItem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUnwrappedNestedItem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUnwrappedNestedItem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUnwrappedNestedStructItem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUnwrappedNestedStructItem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUnwrappedNestedNullableStructItem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUnwrappedNestedNullableStructItem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly FieldInfo s_attributeNamesField = typeof(FastReadPlan).GetField(nameof(FastReadPlan.AttributeNames), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo s_elementNamesField = typeof(FastReadPlan).GetField(nameof(FastReadPlan.ElementNames), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo s_elementNamespacesField = typeof(FastReadPlan).GetField(nameof(FastReadPlan.ElementNamespaces), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo s_elementsField = typeof(FastReadPlan).GetField(nameof(FastReadPlan.Elements), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo s_childPlansField = typeof(FastReadPlan).GetField(nameof(FastReadPlan.ChildPlans), BindingFlags.NonPublic | BindingFlags.Instance)!;

    private static bool CanCompileReadPlan(FastReadPlan plan)
    {
        if (plan.PolymorphicTable is not null || plan.UnionTable is not null || plan.HasChoiceOrArrayItemRules ||
            plan.RequiresDeferredMaterialization || (plan.Ctor is null && !plan.IsImplicitStructDefault) ||
            ((plan.IsParameterized || plan.Type.IsValueType) && plan.HasLeafConverters))
            return false;

        for (int i = 0; i < plan.Attributes.Length; i++)
        {
            FastReadAttr a = plan.Attributes[i];
            if (a.IsIgnoredWhenReading) continue;
            if (a.Scalar == FastScalarKind.None) return false;
            if (a.ParamSlot < 0 && a.AutoProp?.SetMethod is null && a.ClrField is null) return false;
        }

        if (plan.TextProp is { } tpCheck)
        {
            if (tpCheck.Scalar == FastScalarKind.None) return false;
            if (tpCheck.ParamSlot < 0 && tpCheck.AutoProp?.SetMethod is null && tpCheck.ClrField is null) return false;
        }

        for (int i = 0; i < plan.Elements.Length; i++)
        {
            FastReadProp p = plan.Elements[i];
            if (!p.IsCollectionNullable) return false;
            if (p.Kind == FastPropKind.IgnoredWhenReading) continue;
            if (p.Kind == FastPropKind.LeafConverter)
            {
                if (plan.IsParameterized || plan.Type.IsValueType || p.LeafConverter is null || p.Setter is null) return false;
                continue;
            }
            if (p.ParamSlot < 0 && p.AutoProp?.SetMethod is null && p.ClrField is null) return false;
            if (p.Kind == FastPropKind.ScalarElement)
            {
                if (p.Scalar == FastScalarKind.None) return false;
                if (!p.IsNullableValueType &&
                    p.Scalar is not (FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum or FastScalarKind.ExtendedNumeric) &&
                    GetCompiledScalarReader(p.Scalar) is null)
                    return false;
            }
            else if (p.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList or FastPropKind.ScalarDictionary)
            {
                if (p.Scalar == FastScalarKind.None) return false;
            }
            else if (p.Kind is FastPropKind.NestedDictionary)
            {
                if (p.ChildPlan is null) return false;
            }
            else if (p.Kind is FastPropKind.CollectionDictionary)
            {
                if (p.ValueProp is null) return false;
            }
            else if (p.Kind is not (FastPropKind.NestedElement or FastPropKind.NestedList or FastPropKind.NestedArray))
            {
                return false;
            }
        }
        return true;
    }

    private static void PrecompileChildReadPlanTree(FastReadPlan cp)
    {
        if (Volatile.Read(ref cp.CompilationState) == CompilationCompleted)
            return;

        if (cp.UnionTable is { } unionTable)
        {
            lock (s_compileLock)
            {
                if (cp.CompilationState != CompilationUncompiled)
                    return;

                int nextState = CompilationUncompiled;
                cp.CompilationState = CompilationInProgress;
                try
                {
                    PrecompileUnionReadChildPlans(unionTable);
                    nextState = CompilationCompleted;
                }
                finally
                {
                    Volatile.Write(ref cp.CompilationState, nextState);
                }
            }
            return;
        }
        if (cp.PolymorphicTable is { } table)
        {
            lock (s_compileLock)
            {
                if (cp.CompilationState != CompilationUncompiled)
                    return;

                int nextState = CompilationUncompiled;
                cp.CompilationState = CompilationInProgress;
                try
                {
                    if (table.BasePlan is { } bp && !bp.Type.IsValueType && Volatile.Read(ref bp.CompilationState) != CompilationCompleted)
                        TryEnsureCompiledReader(bp);
                    FastPolymorphicReadEntry[] entries = table.Entries;
                    for (int i = 0; i < entries.Length; i++)
                    {
                        FastReadPlan dp = entries[i].DerivedPlan;
                        if (!dp.Type.IsValueType && Volatile.Read(ref dp.CompilationState) != CompilationCompleted)
                            TryEnsureCompiledReader(dp);
                    }
                    nextState = CompilationCompleted;
                }
                finally
                {
                    Volatile.Write(ref cp.CompilationState, nextState);
                }
            }
            return;
        }
        if (!cp.Type.IsValueType && Volatile.Read(ref cp.CompilationState) != CompilationCompleted)
            TryEnsureCompiledReader(cp);
    }

    private static void PrecompileChildReadPlans(FastReadPlan plan)
    {
        for (int i = 0; i < plan.Elements.Length; i++)
        {
            FastReadProp ep = plan.Elements[i];
            if (ep.ChildPlan is { } cp)
                PrecompileChildReadPlanTree(cp);
            if (ep.ArrayItemLevel is { } level)
                PrecompileArrayItemLevelChildReadPlans(level);
            for (FastReadProp? cur = ep.ValueProp; cur is not null; cur = cur.ValueProp)
            {
                if (cur.ChildPlan is { } vcp)
                    PrecompileChildReadPlanTree(vcp);
            }
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; only closed internal helpers are instantiated on JIT.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; List<T>.ToArray is preserved on JIT.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    private static CompiledObjectReader? TryEnsureCompiledReader(FastReadPlan plan)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported) return null;
        if (Volatile.Read(ref plan.CompilationState) == CompilationCompleted)
            return plan.CompiledReader;

        lock (s_compileLock)
        {
            if (plan.CompilationState != CompilationUncompiled)
                return plan.CompiledReader;

            int nextState = CompilationUncompiled;
            plan.CompilationState = CompilationInProgress;
            try
            {
                if (!CanCompileReadPlan(plan))
                {
                    nextState = CompilationCompleted;
                    return null;
                }

                PrecompileChildReadPlans(plan);

                var dm = new DynamicMethod(
                    "StxFastRead_" + plan.Type.Name,
                    typeof(bool),
                    [typeof(FastReadPlan), typeof(FastXmlReader).MakeByRefType(), typeof(object).MakeByRefType()],
                    typeof(ReflectionFastRead).Module,
                    skipVisibility: true);

                EmitObjectReaderIL(dm.GetILGenerator(), plan, typeof(object));
                var compiled = dm.CreateDelegate<CompiledObjectReader>();
                plan.CompiledReader = compiled;
                nextState = CompilationCompleted;
                return compiled;
            }
            finally
            {
                Volatile.Write(ref plan.CompilationState, nextState);
            }
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; only closed internal helpers are instantiated on JIT.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; List<T>.ToArray is preserved on JIT.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    private static CompiledTypedReader<T>? TryEnsureCompiledTypedReader<T>(FastReadPlan plan)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported || typeof(T) != plan.Type) return null;
        if (Volatile.Read(ref plan.TypedStructCompilationState) == CompilationCompleted)
            return (CompiledTypedReader<T>?)plan.CompiledTypedStructReader;

        lock (s_compileLock)
        {
            if (plan.TypedStructCompilationState != CompilationUncompiled)
                return (CompiledTypedReader<T>?)plan.CompiledTypedStructReader;

            int nextState = CompilationUncompiled;
            plan.TypedStructCompilationState = CompilationInProgress;
            try
            {
                if (!CanCompileReadPlan(plan))
                {
                    nextState = CompilationCompleted;
                    return null;
                }

                PrecompileChildReadPlans(plan);

                var dm = new DynamicMethod(
                    "StxFastReadTyped_" + plan.Type.Name,
                    typeof(bool),
                    [typeof(FastReadPlan), typeof(FastXmlReader).MakeByRefType(), typeof(T).MakeByRefType()],
                    typeof(ReflectionFastRead).Module,
                    skipVisibility: true);

                EmitObjectReaderIL(dm.GetILGenerator(), plan, typeof(T));
                var compiled = dm.CreateDelegate<CompiledTypedReader<T>>();
                plan.CompiledTypedStructReader = compiled;
                nextState = CompilationCompleted;
                return compiled;
            }
            finally
            {
                Volatile.Write(ref plan.TypedStructCompilationState, nextState);
            }
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; only closed internal helpers are instantiated on JIT.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; List<T>.ToArray is preserved on JIT.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    private static CompiledTypedReader<TNullable>? TryEnsureCompiledTypedNullableReader<TNullable>(FastReadPlan plan)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported || Nullable.GetUnderlyingType(typeof(TNullable)) != plan.Type) return null;
        if (Volatile.Read(ref plan.TypedNullableStructCompilationState) == CompilationCompleted)
            return (CompiledTypedReader<TNullable>?)plan.CompiledTypedNullableStructReader;

        lock (s_compileLock)
        {
            if (plan.TypedNullableStructCompilationState != CompilationUncompiled)
                return (CompiledTypedReader<TNullable>?)plan.CompiledTypedNullableStructReader;

            int nextState = CompilationUncompiled;
            plan.TypedNullableStructCompilationState = CompilationInProgress;
            try
            {
                if (!CanCompileReadPlan(plan))
                {
                    nextState = CompilationCompleted;
                    return null;
                }

                PrecompileChildReadPlans(plan);

                var dm = new DynamicMethod(
                    "StxFastReadNullable_" + plan.Type.Name,
                    typeof(bool),
                    [typeof(FastReadPlan), typeof(FastXmlReader).MakeByRefType(), typeof(TNullable).MakeByRefType()],
                    typeof(ReflectionFastRead).Module,
                    skipVisibility: true);

                EmitObjectReaderIL(dm.GetILGenerator(), plan, typeof(TNullable));
                var compiled = dm.CreateDelegate<CompiledTypedReader<TNullable>>();
                plan.CompiledTypedNullableStructReader = compiled;
                nextState = CompilationCompleted;
                return compiled;
            }
            finally
            {
                Volatile.Write(ref plan.TypedNullableStructCompilationState, nextState);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static CompiledTypedReader<TStruct>? GetOrCompileTypedStructReader<TStruct>(FastReadPlan plan)
        where TStruct : struct
    {
        if (plan.RequiresDeferredMaterialization) return null;
        if (plan.CompiledTypedStructReader is CompiledTypedReader<TStruct> existing)
            return existing;
        if (RuntimeFeature.IsDynamicCodeSupported && Volatile.Read(ref plan.TypedStructCompilationState) != CompilationCompleted)
            return TryEnsureCompiledTypedReader<TStruct>(plan);
        return null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ReadStructTypedDispatch<T>(FastReadPlan plan, bool isNullableResult, ref FastXmlReader r, out T result)
    {
        if (plan.UnionTable is not null)
        {
            if (!ReadUnionInterpreted(plan, ref r, out object? unionBoxed))
            {
                result = default!;
                return false;
            }
            result = (T)unionBoxed!;
            return true;
        }
        if (r.DiscriminatorMode == FastDiscriminatorMode.XsiType && r.HasAttributes && !r.IsConsumedXsiTypeAtCurrentDepth && r.HasXsiTypeAttribute())
        {
            result = default!;
            return false;
        }
        if (!plan.RequiresDeferredMaterialization && RuntimeFeature.IsDynamicCodeSupported)
        {
            if (isNullableResult)
            {
                if (plan.CompiledTypedNullableStructReader is CompiledTypedReader<T> compiledNull)
                    return compiledNull(plan, ref r, out result);
                if (Volatile.Read(ref plan.TypedNullableStructCompilationState) != CompilationCompleted && Interlocked.Increment(ref plan.HitCount) >= 2)
                {
                    CompiledTypedReader<T>? builtNull = TryEnsureCompiledTypedNullableReader<T>(plan);
                    if (builtNull is not null)
                        return builtNull(plan, ref r, out result);
                }
            }
            else
            {
                if (plan.CompiledTypedStructReader is CompiledTypedReader<T> compiled)
                    return compiled(plan, ref r, out result);
                if (Volatile.Read(ref plan.TypedStructCompilationState) != CompilationCompleted && Interlocked.Increment(ref plan.HitCount) >= 2)
                {
                    CompiledTypedReader<T>? built = TryEnsureCompiledTypedReader<T>(plan);
                    if (built is not null)
                        return built(plan, ref r, out result);
                }
            }
        }

        if (!ReadObjectInterpreted(plan, ref r, out object? boxed))
        {
            result = default!;
            return false;
        }
        result = (T)boxed!;
        return true;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; only closed internal helpers are instantiated on JIT.")]
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; Nullable<T> constructor is preserved on JIT.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; List<T>.ToArray is preserved on JIT.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    private static void EmitObjectReaderIL(ILGenerator il, FastReadPlan plan, Type outArgType)
    {
        bool ownerIsStruct = plan.Type.IsValueType;
        ConstructorInfo? ctor = plan.Ctor;

        LocalBuilder objLocal = il.DeclareLocal(plan.Type);
        LocalBuilder seenLocal = il.DeclareLocal(typeof(ulong));
        LocalBuilder tagLocal = il.DeclareLocal(typeof(ReadOnlySpan<byte>));
        LocalBuilder localNameLocal = il.DeclareLocal(typeof(ReadOnlySpan<byte>));
        LocalBuilder elemNsLocal = il.DeclareLocal(typeof(string));
        LocalBuilder namesLocal = il.DeclareLocal(typeof(byte[][]));
        LocalBuilder ignoreCaseLocal = il.DeclareLocal(typeof(bool));

        Label failLabel = il.DefineLabel();
        Label loopHead = il.DefineLabel();
        Label loopClosed = il.DefineLabel();
        Label loopDone = il.DefineLabel();

        // result = default;
        if (outArgType == typeof(object))
        {
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Stind_Ref);
        }
        else
        {
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Initobj, outArgType);
        }

        if (plan.HasAttributes || plan.Elements.Length > 0)
        {
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldfld, s_ignoreCaseField);
            il.Emit(OpCodes.Stloc, ignoreCaseLocal);
        }

        LocalBuilder[]? paramLocals = null;
        Type[]? slotTypes = null;
        LocalBuilder?[]? unboundLocals = null;
        if (!plan.IsParameterized)
        {
            if (ctor is not null)
            {
                // var obj = new T(); (invokes explicit public parameterless ctor for both classes and C# 10+ structs)
                il.Emit(OpCodes.Newobj, ctor);
                il.Emit(OpCodes.Stloc, objLocal);
            }
            else
            {
                // Implicit default struct (no declared parameterless constructor)
                il.Emit(OpCodes.Ldloca, objLocal);
                il.Emit(OpCodes.Initobj, plan.Type);
            }
        }
        else
        {
            object?[] defaults = plan.ParamDefaults!;
            slotTypes = new Type[defaults.Length];
            unboundLocals = new LocalBuilder?[plan.TotalPropertyCount];

            for (int i = 0; i < plan.Attributes.Length; i++)
            {
                FastReadAttr a = plan.Attributes[i];
                if (a.IsIgnoredWhenReading) continue;
                if (a.ParamSlot >= 0) slotTypes[a.ParamSlot] = a.MemberType;
                else unboundLocals[a.PropIndex] = il.DeclareLocal(a.MemberType);
            }
            if (plan.TextProp is { } tpSlot)
            {
                if (tpSlot.ParamSlot >= 0) slotTypes[tpSlot.ParamSlot] = tpSlot.MemberType;
                else unboundLocals[tpSlot.PropIndex] = il.DeclareLocal(tpSlot.MemberType);
            }
            for (int i = 0; i < plan.Elements.Length; i++)
            {
                FastReadProp p = plan.Elements[i];
                if (p.Kind == FastPropKind.IgnoredWhenReading) continue;
                if (p.ParamSlot >= 0) slotTypes[p.ParamSlot] = p.MemberType;
                else unboundLocals[p.PropIndex] = il.DeclareLocal(p.MemberType);
            }

            // Unused constructor/init slots (if any member wasn't in Attributes/TextProp/Elements) resolve from Ctor/InitializerProps
            ParameterInfo[]? ctorPars = ctor?.GetParameters();
            for (int s = 0; s < defaults.Length; s++)
            {
                slotTypes[s] ??= s < plan.CtorParamCount
                    ? ctorPars![s].ParameterType
                    : plan.InitializerProps![s - plan.CtorParamCount].PropertyType;
            }

            paramLocals = new LocalBuilder[defaults.Length];
            for (int s = 0; s < defaults.Length; s++)
            {
                paramLocals[s] = il.DeclareLocal(slotTypes[s]);
                if (defaults[s] is not null)
                    EmitInitParamDefault(il, paramLocals[s], slotTypes[s], defaults[s]!, s);
            }
        }

        // ulong seen = 0;
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Conv_I8);
        il.Emit(OpCodes.Stloc, seenLocal);

        // Single-pass zero-boxing compiled attribute loop if attributes are present on plan
        if (plan.HasAttributes)
        {
            EmitCompiledAttributeLoop(il, plan, objLocal, paramLocals, unboundLocals, seenLocal, ignoreCaseLocal, failLabel);
        }
        else if (plan.UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow)
        {
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, s_hasDisallowedExplicitEmptyAttrs);
            il.Emit(OpCodes.Brtrue, failLabel);
        }
        else if (plan.UnmappedMemberHandling is null)
        {
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, s_hasDisallowedRoutineElemAttrs);
            il.Emit(OpCodes.Brtrue, failLabel);
        }

        if (plan.TextProp is { } tpEmit)
        {
            LocalBuilder textDst = plan.IsParameterized
                ? (tpEmit.ParamSlot >= 0 ? paramLocals![tpEmit.ParamSlot] : unboundLocals![tpEmit.PropIndex]!)
                : il.DeclareLocal(tpEmit.MemberType);
            if (tpEmit.Scalar == FastScalarKind.String)
            {
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldloca, textDst);
                il.Emit(OpCodes.Call, s_readStringTextValue);
                il.Emit(OpCodes.Brfalse, failLabel);
                ulong textBit = 1UL << tpEmit.PropIndex;
                il.Emit(OpCodes.Ldloc, seenLocal);
                il.Emit(OpCodes.Ldc_I8, unchecked((long)textBit));
                il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Stloc, seenLocal);
            }
            else
            {
                LocalBuilder boxedText = il.DeclareLocal(typeof(object));
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldloca, boxedText);
                il.Emit(OpCodes.Ldloca, seenLocal);
                il.Emit(OpCodes.Call, s_readBoxedTextValue);
                il.Emit(OpCodes.Brfalse, failLabel);
                il.Emit(OpCodes.Ldloc, boxedText);
                il.Emit(tpEmit.MemberType.IsValueType ? OpCodes.Unbox_Any : OpCodes.Castclass, tpEmit.MemberType);
                il.Emit(OpCodes.Stloc, textDst);
            }
            if (!plan.IsParameterized)
                EmitStoreToInstance(il, objLocal, textDst, tpEmit.AutoProp, tpEmit.ClrField);
            il.Emit(OpCodes.Br, loopDone);
        }
        else
        {
            LocalBuilder?[]? unwrappedLocals = plan.HasUnwrappedCollections ? new LocalBuilder?[plan.Elements.Length] : null;
            if (unwrappedLocals is not null)
            {
                for (int i = 0; i < plan.Elements.Length; i++)
                {
                    FastReadProp p = plan.Elements[i];
                    if (!p.IsUnwrapped || p.Kind == FastPropKind.IgnoredWhenReading) continue;
                    Type listType = typeof(List<>).MakeGenericType(p.ItemType);
                    unwrappedLocals[i] = il.DeclareLocal(listType);
                }
            }

            // if (r.IsSelfClosing) goto loopDone;
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, s_getIsSelfClosing);
            il.Emit(OpCodes.Brtrue, loopDone);

            int elemCount = plan.Elements.Length;
            LocalBuilder? nextExpectedLocal = null;
            LocalBuilder? elemNamespacesLocal = null;
            if (elemCount > 0)
            {
                // byte[][] names = plan.ElementNames;
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, s_elementNamesField);
                il.Emit(OpCodes.Stloc, namesLocal);
            }
            if (elemCount >= 2)
            {
                nextExpectedLocal = il.DeclareLocal(typeof(int));
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Stloc, nextExpectedLocal);

                if (!plan.AllEmptyElementNamespaces)
                {
                    elemNamespacesLocal = il.DeclareLocal(typeof(string[]));
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, s_elementNamespacesField);
                    il.Emit(OpCodes.Stloc, elemNamespacesLocal);
                }
            }

            Label unknownElemLabel = il.DefineLabel();
            Label[]? bodyLabels = elemCount > 0 ? new Label[elemCount] : null;
            if (bodyLabels is not null)
            {
                for (int i = 0; i < elemCount; i++)
                    bodyLabels[i] = il.DefineLabel();
            }

            // while (r.NextTag(out tagName))
            il.MarkLabel(loopHead);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldloca, tagLocal);
            il.Emit(OpCodes.Call, s_nextTag);
            il.Emit(OpCodes.Brfalse, loopClosed);

            // if (!r.TryResolveElementTag(tagLocal, out localNameLocal, out elemNsLocal)) goto failLabel;
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldloc, tagLocal);
            il.Emit(OpCodes.Ldloca, localNameLocal);
            il.Emit(OpCodes.Ldloca, elemNsLocal);
            il.Emit(OpCodes.Call, s_tryResolveElementTag);
            il.Emit(OpCodes.Brfalse, failLabel);

            if (elemCount > 0)
            {
                EmitElementDispatch(il, plan, localNameLocal, elemNsLocal, namesLocal, elemNamespacesLocal, nextExpectedLocal, ignoreCaseLocal, bodyLabels!, unknownElemLabel);

                // Emit each matched property body once, updating nextExpectedLocal and looping back.
                for (int i = 0; i < elemCount; i++)
                {
                    FastReadProp p = plan.Elements[i];
                    il.MarkLabel(bodyLabels![i]);

                    ulong bit = 1UL << p.PropIndex;
                    if (!p.IsUnwrapped)
                    {
                        // Duplicate check: if ((seen & (1UL << p.PropIndex)) != 0) goto failLabel;
                        il.Emit(OpCodes.Ldloc, seenLocal);
                        il.Emit(OpCodes.Ldc_I8, unchecked((long)bit));
                        il.Emit(OpCodes.And);
                        il.Emit(OpCodes.Brtrue, failLabel);
                    }

                    // seen |= bit;
                    il.Emit(OpCodes.Ldloc, seenLocal);
                    il.Emit(OpCodes.Ldc_I8, unchecked((long)bit));
                    il.Emit(OpCodes.Or);
                    il.Emit(OpCodes.Stloc, seenLocal);

                    if (p.Kind == FastPropKind.IgnoredWhenReading)
                    {
                        il.Emit(OpCodes.Ldarg_1);
                        il.Emit(OpCodes.Ldloc, tagLocal);
                        il.Emit(OpCodes.Call, s_trySkipElement);
                        il.Emit(OpCodes.Brfalse, failLabel);
                    }
                    else if (p.IsUnwrapped)
                    {
                        LocalBuilder listLocal = unwrappedLocals![i]!;
                        if (p.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList)
                        {
                            MethodInfo helper;
                            if (p.Scalar == FastScalarKind.String)
                            {
                                helper = s_readUnwrappedStringItem;
                            }
                            else if (p.Scalar == FastScalarKind.ByteArray)
                            {
                                helper = s_readUnwrappedByteArrayItem;
                            }
                            else if (p.Scalar == FastScalarKind.Uri)
                            {
                                helper = s_readUnwrappedUriItem;
                            }
                            else if (p.Scalar == FastScalarKind.Version)
                            {
                                helper = s_readUnwrappedVersionItem;
                            }
                            else if (ReflectionFastCommon.IsReferenceScalar(p.Scalar))
                            {
                                helper = s_readUnwrappedRefScalarItem.MakeGenericMethod(p.ItemType);
                            }
                            else if (p.Scalar == FastScalarKind.DataContractDateTimeOffset)
                            {
                                helper = p.IsNullableValueType
                                    ? s_readUnwrappedNullableDcDateTimeOffsetItem
                                    : s_readUnwrappedDcDateTimeOffsetItem;
                            }
                            else if (p.IsNullableValueType)
                            {
                                Type underlying = Nullable.GetUnderlyingType(p.ItemType)!;
                                helper = (p.Scalar == FastScalarKind.DataContractEnum
                                    ? s_readUnwrappedNullableDataContractEnumItem
                                    : s_readUnwrappedNullableScalarItem).MakeGenericMethod(underlying);
                            }
                            else
                            {
                                helper = (p.Scalar == FastScalarKind.DataContractEnum
                                    ? s_readUnwrappedDataContractEnumItem
                                    : s_readUnwrappedScalarItem).MakeGenericMethod(p.ItemType);
                            }
                            il.Emit(OpCodes.Ldarg_1);
                            il.Emit(OpCodes.Ldloca, listLocal);
                            il.Emit(OpCodes.Call, helper);
                            il.Emit(OpCodes.Brfalse, failLabel);
                        }
                        else
                        {
                            Type itemType = p.ChildPlan!.Type;
                            MethodInfo genericHelper = itemType.IsValueType
                                ? (p.IsNullableValueType ? s_readUnwrappedNestedNullableStructItem : s_readUnwrappedNestedStructItem).MakeGenericMethod(itemType)
                                : s_readUnwrappedNestedItem.MakeGenericMethod(itemType);
                            il.Emit(OpCodes.Ldarg_0);
                            il.Emit(OpCodes.Ldfld, s_childPlansField);
                            il.Emit(OpCodes.Ldc_I4, i);
                            il.Emit(OpCodes.Ldelem_Ref);
                            il.Emit(OpCodes.Ldarg_1);
                            il.Emit(OpCodes.Ldloca, listLocal);
                            il.Emit(OpCodes.Call, genericHelper);
                            il.Emit(OpCodes.Brfalse, failLabel);
                        }
                    }
                    else if (p.Kind == FastPropKind.LeafConverter)
                    {
                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(OpCodes.Ldfld, s_elementsField);
                        il.Emit(OpCodes.Ldc_I4, i);
                        il.Emit(OpCodes.Ldelem_Ref);
                        il.Emit(OpCodes.Ldloc, objLocal);
                        il.Emit(OpCodes.Ldarg_1);
                        il.Emit(OpCodes.Call, s_tryCaptureLeafConverter);
                        il.Emit(OpCodes.Brfalse, failLabel);
                    }
                    else if (p.Kind == FastPropKind.ScalarElement)
                    {
                        LocalBuilder valLocal = plan.IsParameterized
                            ? (p.ParamSlot >= 0 ? paramLocals![p.ParamSlot] : unboundLocals![p.PropIndex]!)
                            : il.DeclareLocal(p.MemberType);
                        MethodInfo helper = p.IsNullableValueType
                            ? (p.Scalar == FastScalarKind.DataContractDateTimeOffset
                                ? s_readNullableDcDateTimeOffsetElem
                                : (p.Scalar == FastScalarKind.DataContractEnum
                                    ? s_readNullableDataContractEnumElem
                                    : s_readNullableScalarElem).MakeGenericMethod(p.ActualType))
                            : p.Scalar switch
                            {
                                FastScalarKind.Enum => s_readEnumElem.MakeGenericMethod(p.ActualType),
                                FastScalarKind.ExtendedEnum => s_readExtendedEnumElem.MakeGenericMethod(p.ActualType),
                                FastScalarKind.DataContractEnum => s_readDataContractEnumElem.MakeGenericMethod(p.ActualType),
                                FastScalarKind.ExtendedNumeric => s_readExtendedNumericElem.MakeGenericMethod(p.ActualType),
                                _ => GetCompiledScalarReader(p.Scalar)!
                            };
                        il.Emit(OpCodes.Ldarg_1);
                        il.Emit(OpCodes.Ldloca, valLocal);
                        il.Emit(OpCodes.Call, helper);
                        il.Emit(OpCodes.Brfalse, failLabel);
                        if (!p.IsSetNullable && (!p.MemberType.IsValueType || p.IsNullableValueType))
                            EmitRejectNullIfRespectNullable(il, valLocal, p.MemberType, p.IsNullableValueType, failLabel);
                        if (!plan.IsParameterized)
                            EmitStoreToInstance(il, objLocal, valLocal, p.AutoProp, p.ClrField);
                    }
                    else if (p.Kind == FastPropKind.ScalarArray)
                    {
                        Type arrType = p.ItemType.MakeArrayType();
                        LocalBuilder arrLocal = plan.IsParameterized
                            ? (p.ParamSlot >= 0 ? paramLocals![p.ParamSlot] : unboundLocals![p.PropIndex]!)
                            : il.DeclareLocal(arrType);
                        MethodInfo helper;
                        if (p.Scalar == FastScalarKind.String)
                            helper = s_readStringArrayElem;
                        else if (p.Scalar == FastScalarKind.ByteArray)
                            helper = s_readByteArrayArrayElem;
                        else if (p.Scalar == FastScalarKind.Uri)
                            helper = s_readUriArrayElem;
                        else if (p.Scalar == FastScalarKind.Version)
                            helper = s_readVersionArrayElem;
                        else if (ReflectionFastCommon.IsReferenceScalar(p.Scalar))
                            helper = s_readRefScalarArrayElem.MakeGenericMethod(p.ItemType);
                        else if (p.Scalar == FastScalarKind.DataContractDateTimeOffset)
                            helper = p.IsNullableValueType ? s_readNullableDcDateTimeOffsetArrayElem : s_readDcDateTimeOffsetArrayElem;
                        else if (p.IsNullableValueType)
                            helper = (p.Scalar == FastScalarKind.DataContractEnum
                                ? s_readNullableDataContractEnumArrayElem
                                : s_readNullableScalarArrayElem).MakeGenericMethod(Nullable.GetUnderlyingType(p.ItemType)!);
                        else
                            helper = (p.Scalar == FastScalarKind.DataContractEnum
                                ? s_readDataContractEnumArrayElem
                                : s_readScalarArrayElem).MakeGenericMethod(p.ItemType);
                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(OpCodes.Ldfld, s_elementsField);
                        il.Emit(OpCodes.Ldc_I4, i);
                        il.Emit(OpCodes.Ldelem_Ref);
                        il.Emit(OpCodes.Ldarg_1);
                        il.Emit(OpCodes.Ldloca, arrLocal);
                        il.Emit(OpCodes.Call, helper);
                        il.Emit(OpCodes.Brfalse, failLabel);
                        if (!p.IsSetNullable)
                            EmitRejectNullIfRespectNullable(il, arrLocal, arrType, isNullableValueType: false, failLabel);
                        if (!plan.IsParameterized)
                            EmitStoreToInstance(il, objLocal, arrLocal, p.AutoProp, p.ClrField);
                    }
                    else if (p.Kind == FastPropKind.ScalarList)
                    {
                        Type listType = typeof(List<>).MakeGenericType(p.ItemType);
                        LocalBuilder listLocal = il.DeclareLocal(listType);
                        MethodInfo helper;
                        if (p.Scalar == FastScalarKind.String)
                            helper = s_readStringListElem;
                        else if (p.Scalar == FastScalarKind.ByteArray)
                            helper = s_readByteArrayListElem;
                        else if (p.Scalar == FastScalarKind.Uri)
                            helper = s_readUriListElem;
                        else if (p.Scalar == FastScalarKind.Version)
                            helper = s_readVersionListElem;
                        else if (ReflectionFastCommon.IsReferenceScalar(p.Scalar))
                            helper = s_readRefScalarListElem.MakeGenericMethod(p.ItemType);
                        else if (p.Scalar == FastScalarKind.DataContractDateTimeOffset)
                            helper = p.IsNullableValueType ? s_readNullableDcDateTimeOffsetListElem : s_readDcDateTimeOffsetListElem;
                        else if (p.IsNullableValueType)
                            helper = (p.Scalar == FastScalarKind.DataContractEnum
                                ? s_readNullableDataContractEnumListElem
                                : s_readNullableScalarListElem).MakeGenericMethod(Nullable.GetUnderlyingType(p.ItemType)!);
                        else
                            helper = (p.Scalar == FastScalarKind.DataContractEnum
                                ? s_readDataContractEnumListElem
                                : s_readScalarListElem).MakeGenericMethod(p.ItemType);
                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(OpCodes.Ldfld, s_elementsField);
                        il.Emit(OpCodes.Ldc_I4, i);
                        il.Emit(OpCodes.Ldelem_Ref);
                        il.Emit(OpCodes.Ldarg_1);
                        il.Emit(OpCodes.Ldloca, listLocal);
                        il.Emit(OpCodes.Call, helper);
                        il.Emit(OpCodes.Brfalse, failLabel);
                        if (!p.IsSetNullable && p.CollectionKind != FastCollectionKind.ImmutableArray)
                            EmitRejectNullIfRespectNullable(il, listLocal, listType, isNullableValueType: false, failLabel);
                        if (plan.IsParameterized)
                            EmitStoreListCollectionToLocal(il, p.ParamSlot >= 0 ? paramLocals![p.ParamSlot] : unboundLocals![p.PropIndex]!, listLocal, p, failLabel);
                        else
                            EmitStoreListCollectionToInstance(il, objLocal, listLocal, p, failLabel);
                    }
                    else if (p.Kind == FastPropKind.NestedElement)
                    {
                        Type childType = p.ChildPlan!.Type;
                        bool childIsStruct = childType.IsValueType;
                        LocalBuilder childLocal = plan.IsParameterized
                            ? (p.ParamSlot >= 0 ? paramLocals![p.ParamSlot] : unboundLocals![p.PropIndex]!)
                            : il.DeclareLocal(p.MemberType);
                        MethodInfo genericHelper = childIsStruct
                            ? (p.IsNullableValueType ? s_readNestedNullableStructElem : s_readNestedStructElem).MakeGenericMethod(childType)
                            : s_readNestedElem.MakeGenericMethod(childType);
                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(OpCodes.Ldfld, s_childPlansField);
                        il.Emit(OpCodes.Ldc_I4, i);
                        il.Emit(OpCodes.Ldelem_Ref);
                        il.Emit(OpCodes.Ldarg_1);
                        il.Emit(OpCodes.Ldloca, childLocal);
                        il.Emit(OpCodes.Call, genericHelper);
                        il.Emit(OpCodes.Brfalse, failLabel);
                        if (!p.IsSetNullable && (!childIsStruct || p.IsNullableValueType))
                            EmitRejectNullIfRespectNullable(il, childLocal, p.MemberType, p.IsNullableValueType, failLabel);
                        if (!plan.IsParameterized)
                            EmitStoreToInstance(il, objLocal, childLocal, p.AutoProp, p.ClrField);
                    }
                    else if (p.Kind == FastPropKind.NestedList)
                    {
                        Type childType = p.ChildPlan!.Type;
                        Type listType = typeof(List<>).MakeGenericType(p.ItemType);
                        LocalBuilder listLocal = il.DeclareLocal(listType);
                        MethodInfo genericHelper = childType.IsValueType
                            ? (p.IsNullableValueType ? s_readNestedNullableStructListElem : s_readNestedStructListElem).MakeGenericMethod(childType)
                            : s_readNestedListElem.MakeGenericMethod(childType);
                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(OpCodes.Ldfld, s_elementsField);
                        il.Emit(OpCodes.Ldc_I4, i);
                        il.Emit(OpCodes.Ldelem_Ref);
                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(OpCodes.Ldfld, s_childPlansField);
                        il.Emit(OpCodes.Ldc_I4, i);
                        il.Emit(OpCodes.Ldelem_Ref);
                        il.Emit(OpCodes.Ldarg_1);
                        il.Emit(OpCodes.Ldloca, listLocal);
                        il.Emit(OpCodes.Call, genericHelper);
                        il.Emit(OpCodes.Brfalse, failLabel);
                        if (!p.IsSetNullable && p.CollectionKind != FastCollectionKind.ImmutableArray)
                            EmitRejectNullIfRespectNullable(il, listLocal, listType, isNullableValueType: false, failLabel);
                        if (plan.IsParameterized)
                            EmitStoreListCollectionToLocal(il, p.ParamSlot >= 0 ? paramLocals![p.ParamSlot] : unboundLocals![p.PropIndex]!, listLocal, p, failLabel);
                        else
                            EmitStoreListCollectionToInstance(il, objLocal, listLocal, p, failLabel);
                    }
                    else if (p.Kind == FastPropKind.ScalarDictionary)
                    {
                        Type dictType = typeof(Dictionary<,>).MakeGenericType(typeof(string), p.ItemType);
                        LocalBuilder dictLocal = il.DeclareLocal(dictType);
                        MethodInfo helper;
                        if (p.Scalar == FastScalarKind.String)
                            helper = s_readStringDictElem;
                        else if (p.Scalar == FastScalarKind.ByteArray)
                            helper = s_readByteArrayDictElem;
                        else if (p.Scalar == FastScalarKind.Uri)
                            helper = s_readUriDictElem;
                        else if (p.Scalar == FastScalarKind.Version)
                            helper = s_readVersionDictElem;
                        else if (ReflectionFastCommon.IsReferenceScalar(p.Scalar))
                            helper = s_readRefScalarDictElem.MakeGenericMethod(p.ItemType);
                        else if (p.Scalar == FastScalarKind.DataContractDateTimeOffset)
                            helper = p.IsNullableValueType ? s_readNullableDcDateTimeOffsetDictElem : s_readDcDateTimeOffsetDictElem;
                        else if (p.IsNullableValueType)
                            helper = (p.Scalar == FastScalarKind.DataContractEnum
                                ? s_readNullableDataContractEnumDictElem
                                : s_readNullableScalarDictElem).MakeGenericMethod(Nullable.GetUnderlyingType(p.ItemType)!);
                        else
                            helper = (p.Scalar == FastScalarKind.DataContractEnum
                                ? s_readDataContractEnumDictElem
                                : s_readScalarDictElem).MakeGenericMethod(p.ItemType);
                        il.Emit(OpCodes.Ldarg_1);
                        il.Emit(OpCodes.Ldloca, dictLocal);
                        il.Emit(OpCodes.Call, helper);
                        il.Emit(OpCodes.Brfalse, failLabel);
                        if (!p.IsSetNullable)
                            EmitRejectNullIfRespectNullable(il, dictLocal, dictType, isNullableValueType: false, failLabel);
                        if (plan.IsParameterized)
                            EmitStoreDictionaryToLocal(il, p.ParamSlot >= 0 ? paramLocals![p.ParamSlot] : unboundLocals![p.PropIndex]!, dictLocal, p);
                        else
                            EmitStoreDictionaryToInstance(il, objLocal, dictLocal, p);
                    }
                    else if (p.Kind == FastPropKind.NestedDictionary)
                    {
                        Type childType = p.ChildPlan!.Type;
                        Type dictType = typeof(Dictionary<,>).MakeGenericType(typeof(string), p.ItemType);
                        LocalBuilder dictLocal = il.DeclareLocal(dictType);
                        MethodInfo genericHelper = childType.IsValueType
                            ? (p.IsNullableValueType ? s_readNestedNullableStructDictElem : s_readNestedStructDictElem).MakeGenericMethod(childType)
                            : s_readNestedDictElem.MakeGenericMethod(childType);
                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(OpCodes.Ldfld, s_childPlansField);
                        il.Emit(OpCodes.Ldc_I4, i);
                        il.Emit(OpCodes.Ldelem_Ref);
                        il.Emit(OpCodes.Ldarg_1);
                        il.Emit(OpCodes.Ldloca, dictLocal);
                        il.Emit(OpCodes.Call, genericHelper);
                        il.Emit(OpCodes.Brfalse, failLabel);
                        if (!p.IsSetNullable)
                            EmitRejectNullIfRespectNullable(il, dictLocal, dictType, isNullableValueType: false, failLabel);
                        if (plan.IsParameterized)
                            EmitStoreDictionaryToLocal(il, p.ParamSlot >= 0 ? paramLocals![p.ParamSlot] : unboundLocals![p.PropIndex]!, dictLocal, p);
                        else
                            EmitStoreDictionaryToInstance(il, objLocal, dictLocal, p);
                    }
                    else if (p.Kind == FastPropKind.CollectionDictionary)
                    {
                        LocalBuilder rawDictLocal = il.DeclareLocal(typeof(object));
                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(OpCodes.Ldfld, s_elementsField);
                        il.Emit(OpCodes.Ldc_I4, i);
                        il.Emit(OpCodes.Ldelem_Ref);
                        il.Emit(OpCodes.Ldarg_1);
                        il.Emit(OpCodes.Ldloca, rawDictLocal);
                        il.Emit(OpCodes.Call, s_readCollectionDictElem);
                        il.Emit(OpCodes.Brfalse, failLabel);
                        if (!p.IsSetNullable)
                            EmitRejectNullIfRespectNullable(il, rawDictLocal, typeof(object), isNullableValueType: false, failLabel);
                        if (plan.IsParameterized)
                        {
                            LocalBuilder dstLocal = p.ParamSlot >= 0 ? paramLocals![p.ParamSlot] : unboundLocals![p.PropIndex]!;
                            il.Emit(OpCodes.Ldloc, rawDictLocal);
                            il.Emit(OpCodes.Castclass, p.MemberType);
                            il.Emit(OpCodes.Stloc, dstLocal);
                        }
                        else
                        {
                            il.Emit(ownerIsStruct ? OpCodes.Ldloca : OpCodes.Ldloc, objLocal);
                            il.Emit(OpCodes.Ldloc, rawDictLocal);
                            il.Emit(OpCodes.Castclass, p.MemberType);
                            if (p.ClrField is not null)
                                il.Emit(OpCodes.Stfld, p.ClrField);
                            else
                                il.Emit(ownerIsStruct ? OpCodes.Call : OpCodes.Callvirt, p.AutoProp!.SetMethod!);
                        }
                    }
                    else // NestedArray
                    {
                        Type childType = p.ChildPlan!.Type;
                        Type arrType = p.ItemType.MakeArrayType();
                        LocalBuilder arrLocal = plan.IsParameterized
                            ? (p.ParamSlot >= 0 ? paramLocals![p.ParamSlot] : unboundLocals![p.PropIndex]!)
                            : il.DeclareLocal(arrType);
                        MethodInfo genericHelper = childType.IsValueType
                            ? (p.IsNullableValueType ? s_readNestedNullableStructArrayElem : s_readNestedStructArrayElem).MakeGenericMethod(childType)
                            : s_readNestedArrayElem.MakeGenericMethod(childType);
                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(OpCodes.Ldfld, s_elementsField);
                        il.Emit(OpCodes.Ldc_I4, i);
                        il.Emit(OpCodes.Ldelem_Ref);
                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(OpCodes.Ldfld, s_childPlansField);
                        il.Emit(OpCodes.Ldc_I4, i);
                        il.Emit(OpCodes.Ldelem_Ref);
                        il.Emit(OpCodes.Ldarg_1);
                        il.Emit(OpCodes.Ldloca, arrLocal);
                        il.Emit(OpCodes.Call, genericHelper);
                        il.Emit(OpCodes.Brfalse, failLabel);
                        if (!p.IsSetNullable)
                            EmitRejectNullIfRespectNullable(il, arrLocal, arrType, isNullableValueType: false, failLabel);
                        if (!plan.IsParameterized)
                            EmitStoreToInstance(il, objLocal, arrLocal, p.AutoProp, p.ClrField);
                    }

                    if (nextExpectedLocal is not null)
                    {
                        // Keep cursor on the same slot for repeating unwrapped collection elements;
                        // advance to i + 1 for ordinary single-occurrence elements.
                        il.Emit(OpCodes.Ldc_I4, p.IsUnwrapped ? i : i + 1);
                        il.Emit(OpCodes.Stloc, nextExpectedLocal);
                    }
                    il.Emit(OpCodes.Br, loopHead);
                }
            }

            // Unknown child element -> reject on Disallow, otherwise TrySkipElement(tagLocal)
            il.MarkLabel(unknownElemLabel);
            if (plan.UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow)
            {
                il.Emit(OpCodes.Br, failLabel);
            }
            else
            {
                if (plan.UnmappedMemberHandling is null)
                {
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Ldfld, s_disallowUnmappedField);
                    il.Emit(OpCodes.Brtrue, failLabel);
                }
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldloc, tagLocal);
                il.Emit(OpCodes.Call, s_trySkipElement);
                il.Emit(OpCodes.Brfalse, failLabel);
                il.Emit(OpCodes.Br, loopHead);
            }

            // loopClosed: NextTag returned false; tagLocal must be non-empty (matching close tag, not EOF/text).
            il.MarkLabel(loopClosed);
            il.Emit(OpCodes.Ldloca, tagLocal);
            il.Emit(OpCodes.Call, s_spanIsEmpty);
            il.Emit(OpCodes.Brtrue, failLabel);

            if (unwrappedLocals is not null)
            {
                for (int i = 0; i < unwrappedLocals.Length; i++)
                {
                    LocalBuilder? listLocal = unwrappedLocals[i];
                    if (listLocal is null) continue;
                    FastReadProp p = plan.Elements[i];
                    Label skipAssign = il.DefineLabel();
                    il.Emit(OpCodes.Ldloc, listLocal);
                    il.Emit(OpCodes.Brfalse, skipAssign);
                    if (!plan.IsParameterized)
                        il.Emit(ownerIsStruct ? OpCodes.Ldloca : OpCodes.Ldloc, objLocal);
                    il.Emit(OpCodes.Ldloc, listLocal);
                    if (p.Kind is FastPropKind.ScalarArray or FastPropKind.NestedArray)
                    {
                        MethodInfo toArray = listLocal.LocalType.GetMethod("ToArray", Type.EmptyTypes)!;
                        il.Emit(OpCodes.Callvirt, toArray);
                    }
                    else if (p.CollectionKind == FastCollectionKind.ObjectModelCollection)
                    {
                        il.Emit(OpCodes.Call, s_wrapObjectModelCollectionOrNull.MakeGenericMethod(p.ItemType));
                    }
                    else if (p.CollectionKind == FastCollectionKind.HashSet)
                    {
                        il.Emit(OpCodes.Call, s_wrapHashSetOrNull.MakeGenericMethod(p.ItemType));
                    }
                    else if (p.CollectionKind == FastCollectionKind.ImmutableArray)
                    {
                        il.Emit(OpCodes.Call, s_wrapImmutableArray.MakeGenericMethod(p.ItemType));
                    }
                    else if (p.CollectionKind == FastCollectionKind.ReadOnlyCollection)
                    {
                        il.Emit(OpCodes.Call, s_wrapReadOnlyCollectionOrNull.MakeGenericMethod(p.ItemType));
                    }
                    else if (p.CollectionKind == FastCollectionKind.FrozenSet)
                    {
                        il.Emit(OpCodes.Call, s_wrapFrozenSetOrNull.MakeGenericMethod(p.ItemType));
                    }
                    if (plan.IsParameterized)
                    {
                        LocalBuilder dstLocal = p.ParamSlot >= 0 ? paramLocals![p.ParamSlot] : unboundLocals![p.PropIndex]!;
                        il.Emit(OpCodes.Stloc, dstLocal);
                    }
                    else if (p.ClrField is not null)
                    {
                        il.Emit(OpCodes.Stfld, p.ClrField);
                    }
                    else
                    {
                        il.Emit(ownerIsStruct ? OpCodes.Call : OpCodes.Callvirt, p.AutoProp!.SetMethod!);
                    }
                    il.MarkLabel(skipAssign);
                }
            }
        }

        // loopDone:
        il.MarkLabel(loopDone);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, s_getStructuralError);
        il.Emit(OpCodes.Brtrue, failLabel);

        if (plan.RequiredMask != 0)
        {
            il.Emit(OpCodes.Ldloc, seenLocal);
            il.Emit(OpCodes.Ldc_I8, unchecked((long)plan.RequiredMask));
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Ldc_I8, unchecked((long)plan.RequiredMask));
            il.Emit(OpCodes.Bne_Un, failLabel);
        }

        if (plan.RequiredCtorParamMask != 0)
        {
            Label skipReqCtor = il.DefineLabel();
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldfld, s_respectReqCtorField);
            il.Emit(OpCodes.Brfalse, skipReqCtor);
            il.Emit(OpCodes.Ldloc, seenLocal);
            il.Emit(OpCodes.Ldc_I8, unchecked((long)plan.RequiredCtorParamMask));
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Ldc_I8, unchecked((long)plan.RequiredCtorParamMask));
            il.Emit(OpCodes.Bne_Un, failLabel);
            il.MarkLabel(skipReqCtor);
        }

        if (plan.IsParameterized)
        {
            if (plan.HasExplicitDefaultValues)
            {
                Label skipParamDefaults = il.DefineLabel();
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldfld, s_applyDefaultsField);
                il.Emit(OpCodes.Brfalse, skipParamDefaults);
                DefaultValueEntry[] defaultEntries = plan.DefaultValues;
                for (int d = 0; d < defaultEntries.Length; d++)
                {
                    ref readonly DefaultValueEntry entry = ref defaultEntries[d];
                    if (entry.ParamSlot < 0) continue;
                    Label alreadySeen = il.DefineLabel();
                    ulong dBit = 1UL << entry.PropIndex;
                    il.Emit(OpCodes.Ldloc, seenLocal);
                    il.Emit(OpCodes.Ldc_I8, unchecked((long)dBit));
                    il.Emit(OpCodes.And);
                    il.Emit(OpCodes.Brtrue, alreadySeen);
                    Type targetType = slotTypes![entry.ParamSlot];
                    LocalBuilder dstParam = paramLocals![entry.ParamSlot];
                    if (entry.DefaultValue is null)
                    {
                        if (targetType.IsValueType)
                        {
                            il.Emit(OpCodes.Ldloca, dstParam);
                            il.Emit(OpCodes.Initobj, targetType);
                        }
                        else
                        {
                            il.Emit(OpCodes.Ldnull);
                            il.Emit(OpCodes.Stloc, dstParam);
                        }
                    }
                    else
                    {
                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(OpCodes.Ldc_I4, d);
                        il.Emit(OpCodes.Call, s_getDefaultValueAt);
                        il.Emit(targetType.IsValueType ? OpCodes.Unbox_Any : OpCodes.Castclass, targetType);
                        il.Emit(OpCodes.Stloc, dstParam);
                    }
                    il.MarkLabel(alreadySeen);
                }
                il.MarkLabel(skipParamDefaults);
            }

            if (ctor is not null)
            {
                for (int c = 0; c < plan.CtorParamCount; c++)
                    il.Emit(OpCodes.Ldloc, paramLocals![c]);
                il.Emit(OpCodes.Newobj, ctor);
                il.Emit(OpCodes.Stloc, objLocal);
            }
            else
            {
                il.Emit(OpCodes.Ldloca, objLocal);
                il.Emit(OpCodes.Initobj, plan.Type);
            }

            PropertyInfo[] inits = plan.InitializerProps!;
            for (int k = 0; k < inits.Length; k++)
            {
                il.Emit(ownerIsStruct ? OpCodes.Ldloca : OpCodes.Ldloc, objLocal);
                il.Emit(OpCodes.Ldloc, paramLocals![plan.CtorParamCount + k]);
                il.Emit(ownerIsStruct ? OpCodes.Call : OpCodes.Callvirt, inits[k].SetMethod!);
            }

            for (int i = 0; i < plan.Attributes.Length; i++)
            {
                FastReadAttr a = plan.Attributes[i];
                if (a.IsIgnoredWhenReading || a.ParamSlot >= 0) continue;
                EmitConditionalUnboundStore(il, objLocal, seenLocal, unboundLocals![a.PropIndex]!, a.PropIndex, a.AutoProp, a.ClrField);
            }
            if (plan.TextProp is { ParamSlot: < 0 } tpUnbound)
            {
                EmitConditionalUnboundStore(il, objLocal, seenLocal, unboundLocals![tpUnbound.PropIndex]!, tpUnbound.PropIndex, tpUnbound.AutoProp, tpUnbound.ClrField);
            }
            for (int i = 0; i < plan.Elements.Length; i++)
            {
                FastReadProp p = plan.Elements[i];
                if (p.Kind == FastPropKind.IgnoredWhenReading || p.ParamSlot >= 0) continue;
                EmitConditionalUnboundStore(il, objLocal, seenLocal, unboundLocals![p.PropIndex]!, p.PropIndex, p.AutoProp, p.ClrField);
            }
        }

        if (plan.HasExplicitDefaultValues)
        {
            Label skipDefaults = il.DefineLabel();
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldfld, s_applyDefaultsField);
            il.Emit(OpCodes.Brfalse, skipDefaults);
            if (ownerIsStruct)
            {
                EmitApplyUnboundDefaultsIL(il, plan, objLocal, seenLocal);
            }
            else
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldloc, objLocal);
                il.Emit(OpCodes.Ldloc, seenLocal);
                il.Emit(OpCodes.Call, s_applyDefaultsHelper);
            }
            il.MarkLabel(skipDefaults);
        }

        if (outArgType == typeof(object))
        {
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldloc, objLocal);
            if (ownerIsStruct)
                il.Emit(OpCodes.Box, plan.Type);
            il.Emit(OpCodes.Stind_Ref);
        }
        else if (outArgType == plan.Type)
        {
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldloc, objLocal);
            il.Emit(OpCodes.Stobj, plan.Type);
        }
        else
        {
            // Nullable<TStruct>
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldloc, objLocal);
            il.Emit(OpCodes.Newobj, outArgType.GetConstructor([plan.Type])!);
            il.Emit(OpCodes.Stobj, outArgType);
        }
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(failLabel);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);
    }

    private static void EmitApplyUnboundDefaultsIL(
        ILGenerator il, FastReadPlan plan, LocalBuilder objLocal, LocalBuilder seenLocal)
    {
        bool ownerIsStruct = plan.Type.IsValueType;
        DefaultValueEntry[] defaultEntries = plan.DefaultValues;
        for (int d = 0; d < defaultEntries.Length; d++)
        {
            ref readonly DefaultValueEntry entry = ref defaultEntries[d];
            if (entry.ParamSlot >= 0) continue;

            Type? memberType = null;
            PropertyInfo? autoProp = null;
            FieldInfo? clrField = null;
            for (int i = 0; i < plan.Attributes.Length; i++)
            {
                if (plan.Attributes[i].PropIndex == entry.PropIndex)
                {
                    memberType = plan.Attributes[i].MemberType;
                    autoProp = plan.Attributes[i].AutoProp;
                    clrField = plan.Attributes[i].ClrField;
                    break;
                }
            }
            if (memberType is null && plan.TextProp is { } tp && tp.PropIndex == entry.PropIndex)
            {
                memberType = tp.MemberType;
                autoProp = tp.AutoProp;
                clrField = tp.ClrField;
            }
            if (memberType is null)
            {
                for (int i = 0; i < plan.Elements.Length; i++)
                {
                    if (plan.Elements[i].PropIndex == entry.PropIndex)
                    {
                        memberType = plan.Elements[i].MemberType;
                        autoProp = plan.Elements[i].AutoProp;
                        clrField = plan.Elements[i].ClrField;
                        break;
                    }
                }
            }
            if (memberType is null || (clrField is null && autoProp?.SetMethod is null))
                continue;

            Label alreadySeen = il.DefineLabel();
            ulong dBit = 1UL << entry.PropIndex;
            il.Emit(OpCodes.Ldloc, seenLocal);
            il.Emit(OpCodes.Ldc_I8, unchecked((long)dBit));
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Brtrue, alreadySeen);

            if (entry.DefaultValue is null && memberType.IsValueType)
            {
                LocalBuilder zeroLocal = il.DeclareLocal(memberType);
                il.Emit(OpCodes.Ldloca, zeroLocal);
                il.Emit(OpCodes.Initobj, memberType);
                il.Emit(ownerIsStruct ? OpCodes.Ldloca : OpCodes.Ldloc, objLocal);
                il.Emit(OpCodes.Ldloc, zeroLocal);
            }
            else
            {
                il.Emit(ownerIsStruct ? OpCodes.Ldloca : OpCodes.Ldloc, objLocal);
                if (entry.DefaultValue is null)
                {
                    il.Emit(OpCodes.Ldnull);
                }
                else
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldc_I4, d);
                    il.Emit(OpCodes.Call, s_getDefaultValueAt);
                    il.Emit(memberType.IsValueType ? OpCodes.Unbox_Any : OpCodes.Castclass, memberType);
                }
            }

            if (clrField is not null)
                il.Emit(OpCodes.Stfld, clrField);
            else
                il.Emit(ownerIsStruct ? OpCodes.Call : OpCodes.Callvirt, autoProp!.SetMethod!);
            il.MarkLabel(alreadySeen);
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported via TryEnsureCompiledReader; only accesses Nullable<T>.HasValue.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported via TryEnsureCompiledReader; only accesses Nullable<T>.HasValue.")]
    private static void EmitRejectNullIfRespectNullable(
        ILGenerator il, LocalBuilder valLocal, Type memberType, bool isNullableValueType, Label failLabel)
    {
        Label notNull = il.DefineLabel();
        if (isNullableValueType)
        {
            il.Emit(OpCodes.Ldloca, valLocal);
            il.Emit(OpCodes.Call, memberType.GetProperty("HasValue")!.GetMethod!);
        }
        else
        {
            il.Emit(OpCodes.Ldloc, valLocal);
        }
        il.Emit(OpCodes.Brtrue, notNull);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldfld, s_respectNullableField);
        il.Emit(OpCodes.Brtrue, failLabel);
        il.MarkLabel(notNull);
    }

    private static void EmitStoreToInstance(ILGenerator il, LocalBuilder objLocal, LocalBuilder valLocal, PropertyInfo? autoProp, FieldInfo? clrField)
    {
        bool isStruct = objLocal.LocalType.IsValueType;
        il.Emit(isStruct ? OpCodes.Ldloca : OpCodes.Ldloc, objLocal);
        il.Emit(OpCodes.Ldloc, valLocal);
        if (clrField is not null)
            il.Emit(OpCodes.Stfld, clrField);
        else
            il.Emit(isStruct ? OpCodes.Call : OpCodes.Callvirt, autoProp!.SetMethod!);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported in TryEnsureCompiledReader.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported in TryEnsureCompiledReader.")]
    private static void EmitStoreListCollectionToInstance(
        ILGenerator il, LocalBuilder objLocal, LocalBuilder listLocal, FastReadProp p, Label failLabel)
    {
        bool isStruct = objLocal.LocalType.IsValueType;
        if (p.CollectionKind == FastCollectionKind.ImmutableArray)
        {
            il.Emit(OpCodes.Ldloc, listLocal);
            il.Emit(OpCodes.Brfalse, failLabel);
            il.Emit(isStruct ? OpCodes.Ldloca : OpCodes.Ldloc, objLocal);
            il.Emit(OpCodes.Ldloc, listLocal);
            il.Emit(OpCodes.Call, s_wrapImmutableArray.MakeGenericMethod(p.ItemType));
        }
        else if (p.CollectionKind == FastCollectionKind.ObjectModelCollection)
        {
            il.Emit(isStruct ? OpCodes.Ldloca : OpCodes.Ldloc, objLocal);
            il.Emit(OpCodes.Ldloc, listLocal);
            il.Emit(OpCodes.Call, s_wrapObjectModelCollectionOrNull.MakeGenericMethod(p.ItemType));
        }
        else if (p.CollectionKind == FastCollectionKind.HashSet)
        {
            il.Emit(isStruct ? OpCodes.Ldloca : OpCodes.Ldloc, objLocal);
            il.Emit(OpCodes.Ldloc, listLocal);
            il.Emit(OpCodes.Call, s_wrapHashSetOrNull.MakeGenericMethod(p.ItemType));
        }
        else if (p.CollectionKind == FastCollectionKind.ReadOnlyCollection)
        {
            il.Emit(isStruct ? OpCodes.Ldloca : OpCodes.Ldloc, objLocal);
            il.Emit(OpCodes.Ldloc, listLocal);
            il.Emit(OpCodes.Call, s_wrapReadOnlyCollectionOrNull.MakeGenericMethod(p.ItemType));
        }
        else if (p.CollectionKind == FastCollectionKind.FrozenSet)
        {
            il.Emit(isStruct ? OpCodes.Ldloca : OpCodes.Ldloc, objLocal);
            il.Emit(OpCodes.Ldloc, listLocal);
            il.Emit(OpCodes.Call, s_wrapFrozenSetOrNull.MakeGenericMethod(p.ItemType));
        }
        else
        {
            EmitStoreToInstance(il, objLocal, listLocal, p.AutoProp, p.ClrField);
            return;
        }

        if (p.ClrField is not null)
            il.Emit(OpCodes.Stfld, p.ClrField);
        else
            il.Emit(isStruct ? OpCodes.Call : OpCodes.Callvirt, p.AutoProp!.SetMethod!);
    }

    private static object? GetDefaultValueAt(FastReadPlan plan, int index) => plan.DefaultValues[index].DefaultValue;

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported in TryEnsureCompiledReader.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported in TryEnsureCompiledReader.")]
    private static void EmitStoreListCollectionToLocal(
        ILGenerator il, LocalBuilder dstLocal, LocalBuilder listLocal, FastReadProp p, Label failLabel)
    {
        if (p.CollectionKind == FastCollectionKind.ImmutableArray)
        {
            il.Emit(OpCodes.Ldloc, listLocal);
            il.Emit(OpCodes.Brfalse, failLabel);
            il.Emit(OpCodes.Ldloc, listLocal);
            il.Emit(OpCodes.Call, s_wrapImmutableArray.MakeGenericMethod(p.ItemType));
        }
        else if (p.CollectionKind == FastCollectionKind.ObjectModelCollection)
        {
            il.Emit(OpCodes.Ldloc, listLocal);
            il.Emit(OpCodes.Call, s_wrapObjectModelCollectionOrNull.MakeGenericMethod(p.ItemType));
        }
        else if (p.CollectionKind == FastCollectionKind.HashSet)
        {
            il.Emit(OpCodes.Ldloc, listLocal);
            il.Emit(OpCodes.Call, s_wrapHashSetOrNull.MakeGenericMethod(p.ItemType));
        }
        else if (p.CollectionKind == FastCollectionKind.ReadOnlyCollection)
        {
            il.Emit(OpCodes.Ldloc, listLocal);
            il.Emit(OpCodes.Call, s_wrapReadOnlyCollectionOrNull.MakeGenericMethod(p.ItemType));
        }
        else if (p.CollectionKind == FastCollectionKind.FrozenSet)
        {
            il.Emit(OpCodes.Ldloc, listLocal);
            il.Emit(OpCodes.Call, s_wrapFrozenSetOrNull.MakeGenericMethod(p.ItemType));
        }
        else
        {
            il.Emit(OpCodes.Ldloc, listLocal);
        }
        il.Emit(OpCodes.Stloc, dstLocal);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported in TryEnsureCompiledReader.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported in TryEnsureCompiledReader.")]
    private static void EmitStoreDictionaryToLocal(
        ILGenerator il, LocalBuilder dstLocal, LocalBuilder dictLocal, FastReadProp p)
    {
        il.Emit(OpCodes.Ldloc, dictLocal);
        if (p.CollectionKind == FastCollectionKind.FrozenDictionary)
            il.Emit(OpCodes.Call, s_wrapFrozenDictionaryOrNull.MakeGenericMethod(p.ItemType));
        else if (p.CollectionKind == FastCollectionKind.ImmutableDictionary)
            il.Emit(OpCodes.Call, s_wrapImmutableDictionaryOrNull.MakeGenericMethod(p.ItemType));
        il.Emit(OpCodes.Stloc, dstLocal);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported in TryEnsureCompiledReader.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported in TryEnsureCompiledReader.")]
    private static void EmitStoreDictionaryToInstance(
        ILGenerator il, LocalBuilder objLocal, LocalBuilder dictLocal, FastReadProp p)
    {
        bool isStruct = objLocal.LocalType.IsValueType;
        if (p.CollectionKind == FastCollectionKind.FrozenDictionary)
        {
            il.Emit(isStruct ? OpCodes.Ldloca : OpCodes.Ldloc, objLocal);
            il.Emit(OpCodes.Ldloc, dictLocal);
            il.Emit(OpCodes.Call, s_wrapFrozenDictionaryOrNull.MakeGenericMethod(p.ItemType));
        }
        else if (p.CollectionKind == FastCollectionKind.ImmutableDictionary)
        {
            il.Emit(isStruct ? OpCodes.Ldloca : OpCodes.Ldloc, objLocal);
            il.Emit(OpCodes.Ldloc, dictLocal);
            il.Emit(OpCodes.Call, s_wrapImmutableDictionaryOrNull.MakeGenericMethod(p.ItemType));
        }
        else
        {
            EmitStoreToInstance(il, objLocal, dictLocal, p.AutoProp, p.ClrField);
            return;
        }

        if (p.ClrField is not null)
            il.Emit(OpCodes.Stfld, p.ClrField);
        else
            il.Emit(isStruct ? OpCodes.Call : OpCodes.Callvirt, p.AutoProp!.SetMethod!);
    }

    private static Collection<T>? WrapObjectModelCollectionOrNull<T>(List<T>? list) =>
        list is null ? null : new Collection<T>(list);

    private static HashSet<T>? WrapHashSetOrNull<T>(List<T>? list) =>
        list is null ? null : new HashSet<T>(list);

    private static ImmutableArray<T> WrapImmutableArray<T>(List<T> list) =>
        ImmutableCollectionsMarshal.AsImmutableArray(list.Count == 0 ? [] : list.ToArray());

    private static void EmitConditionalUnboundStore(
        ILGenerator il,
        LocalBuilder objLocal,
        LocalBuilder seenLocal,
        LocalBuilder valLocal,
        int propIndex,
        PropertyInfo? autoProp,
        FieldInfo? clrField)
    {
        Label skip = il.DefineLabel();
        ulong bit = 1UL << propIndex;
        il.Emit(OpCodes.Ldloc, seenLocal);
        il.Emit(OpCodes.Ldc_I8, unchecked((long)bit));
        il.Emit(OpCodes.And);
        il.Emit(OpCodes.Brfalse, skip);
        EmitStoreToInstance(il, objLocal, valLocal, autoProp, clrField);
        il.MarkLabel(skip);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "slotType is a closed Nullable<T> whose single-arg constructor is always preserved; guarded by RuntimeFeature.IsDynamicCodeSupported.")]
    private static void EmitInitParamDefault(ILGenerator il, LocalBuilder dstLocal, Type slotType, object defaultValue, int slotIndex)
    {
        Type? underlying = Nullable.GetUnderlyingType(slotType);
        Type targetType = underlying ?? slotType;
        bool emittedDirect = true;

        if (targetType == typeof(string) && defaultValue is string s)
        {
            il.Emit(OpCodes.Ldstr, s);
        }
        else if (targetType == typeof(bool) && defaultValue is bool b)
        {
            if (!b && underlying is null) return;
            il.Emit(b ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
        }
        else if (targetType == typeof(int) && defaultValue is int i32)
        {
            if (i32 == 0 && underlying is null) return;
            il.Emit(OpCodes.Ldc_I4, i32);
        }
        else if (targetType == typeof(long) && defaultValue is long i64)
        {
            if (i64 == 0 && underlying is null) return;
            il.Emit(OpCodes.Ldc_I8, i64);
        }
        else if (targetType == typeof(double) && defaultValue is double f64)
        {
            if (BitConverter.DoubleToInt64Bits(f64) == 0 && underlying is null) return;
            il.Emit(OpCodes.Ldc_R8, f64);
        }
        else if (targetType == typeof(float) && defaultValue is float f32)
        {
            if (BitConverter.SingleToInt32Bits(f32) == 0 && underlying is null) return;
            il.Emit(OpCodes.Ldc_R4, f32);
        }
        else if (targetType == typeof(char) && defaultValue is char ch)
        {
            if (ch == '\0' && underlying is null) return;
            il.Emit(OpCodes.Ldc_I4, ch);
        }
        else if (targetType == typeof(byte) && defaultValue is byte u8)
        {
            if (u8 == 0 && underlying is null) return;
            il.Emit(OpCodes.Ldc_I4, (int)u8);
        }
        else if (targetType == typeof(sbyte) && defaultValue is sbyte i8)
        {
            if (i8 == 0 && underlying is null) return;
            il.Emit(OpCodes.Ldc_I4, (int)i8);
        }
        else if (targetType == typeof(short) && defaultValue is short i16)
        {
            if (i16 == 0 && underlying is null) return;
            il.Emit(OpCodes.Ldc_I4, (int)i16);
        }
        else if (targetType == typeof(ushort) && defaultValue is ushort u16)
        {
            if (u16 == 0 && underlying is null) return;
            il.Emit(OpCodes.Ldc_I4, (int)u16);
        }
        else if (targetType == typeof(uint) && defaultValue is uint u32)
        {
            if (u32 == 0 && underlying is null) return;
            il.Emit(OpCodes.Ldc_I4, unchecked((int)u32));
        }
        else if (targetType == typeof(ulong) && defaultValue is ulong u64)
        {
            if (u64 == 0 && underlying is null) return;
            il.Emit(OpCodes.Ldc_I8, unchecked((long)u64));
        }
        else
        {
            emittedDirect = false;
        }

        if (emittedDirect)
        {
            if (underlying is not null)
                il.Emit(OpCodes.Newobj, slotType.GetConstructor([underlying])!);
            il.Emit(OpCodes.Stloc, dstLocal);
            return;
        }

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, s_paramDefaultsField);
        il.Emit(OpCodes.Ldc_I4, slotIndex);
        il.Emit(OpCodes.Ldelem_Ref);
        il.Emit(slotType.IsValueType ? OpCodes.Unbox_Any : OpCodes.Castclass, slotType);
        il.Emit(OpCodes.Stloc, dstLocal);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasDisallowedExplicitEmptyAttributes(ref FastXmlReader r) =>
        r.HasAttributes && r.HasDisallowedScalarAttribute();

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported inside TryEnsureCompiledReader.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported inside TryEnsureCompiledReader.")]
    private static void EmitCompiledAttributeLoop(
        ILGenerator il,
        FastReadPlan plan,
        LocalBuilder objLocal,
        LocalBuilder[]? paramLocals,
        LocalBuilder?[]? unboundLocals,
        LocalBuilder seenLocal,
        LocalBuilder ignoreCaseLocal,
        Label failLabel)
    {
        FastReadAttr[] attrs = plan.Attributes;
        int attrCount = attrs.Length;
        Label skipAttrs = il.DefineLabel();
        Label attrLoopHead = il.DefineLabel();
        Label attrLoopDone = il.DefineLabel();

        // if (!r.HasAttributes) goto skipAttrs;
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, s_getHasAttributes);
        il.Emit(OpCodes.Brfalse, skipAttrs);

        if (plan.UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow)
        {
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Call, s_hasDisallowedPrefixedAttr);
            il.Emit(OpCodes.Brtrue, failLabel);
        }
        else if (plan.UnmappedMemberHandling is null)
        {
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, s_hasDisallowedObjPrefixedAttrs);
            il.Emit(OpCodes.Brtrue, failLabel);
        }

        LocalBuilder cursorLocal = il.DeclareLocal(typeof(int));
        LocalBuilder attrNameLocal = il.DeclareLocal(typeof(ReadOnlySpan<byte>));
        LocalBuilder attrValLocal = il.DeclareLocal(typeof(ReadOnlySpan<byte>));
        LocalBuilder attrNamesLocal = il.DeclareLocal(typeof(byte[][]));
        LocalBuilder? nextAttrLocal = attrCount >= 2 ? il.DeclareLocal(typeof(int)) : null;

        // int cursor = r.AttributeStart;
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, s_getAttributeStart);
        il.Emit(OpCodes.Stloc, cursorLocal);

        // byte[][] attrNames = plan.AttributeNames;
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, s_attributeNamesField);
        il.Emit(OpCodes.Stloc, attrNamesLocal);

        if (nextAttrLocal is not null)
        {
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stloc, nextAttrLocal);
        }

        Label[] attrBodyLabels = new Label[attrCount];
        for (int i = 0; i < attrCount; i++)
            attrBodyLabels[i] = il.DefineLabel();

        Label unknownAttrTarget = plan.UnmappedMemberHandling switch
        {
            XmlUnmappedMemberHandling.Disallow => failLabel,
            XmlUnmappedMemberHandling.Skip => attrLoopHead,
            _ => il.DefineLabel()
        };

        // while (r.TryReadNextUnqualifiedAttribute(ref cursor, out attrName, out attrVal))
        il.MarkLabel(attrLoopHead);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldloca, cursorLocal);
        il.Emit(OpCodes.Ldloca, attrNameLocal);
        il.Emit(OpCodes.Ldloca, attrValLocal);
        il.Emit(OpCodes.Call, s_tryReadNextUnqualifiedAttr);
        il.Emit(OpCodes.Brfalse, attrLoopDone);

        // Speculative declaration-order hint + linear/length-bucket dispatch
        EmitAttributeDispatch(il, plan.AttributeNames, plan.AllAsciiAttributeNames, attrNameLocal, attrNamesLocal, nextAttrLocal, ignoreCaseLocal, attrBodyLabels, unknownAttrTarget);

        if (plan.UnmappedMemberHandling is null)
        {
            il.MarkLabel(unknownAttrTarget);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldfld, s_disallowUnmappedField);
            il.Emit(OpCodes.Brtrue, failLabel);
            il.Emit(OpCodes.Br, attrLoopHead);
        }

        for (int i = 0; i < attrCount; i++)
        {
            FastReadAttr a = attrs[i];
            il.MarkLabel(attrBodyLabels[i]);

            ulong bit = 1UL << a.PropIndex;
            il.Emit(OpCodes.Ldloc, seenLocal);
            il.Emit(OpCodes.Ldc_I8, unchecked((long)bit));
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Brtrue, failLabel);

            il.Emit(OpCodes.Ldloc, seenLocal);
            il.Emit(OpCodes.Ldc_I8, unchecked((long)bit));
            il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Stloc, seenLocal);

            if (!a.IsIgnoredWhenReading)
            {
                LocalBuilder valLocal = plan.IsParameterized
                    ? (a.ParamSlot >= 0 ? paramLocals![a.ParamSlot] : unboundLocals![a.PropIndex]!)
                    : il.DeclareLocal(a.MemberType);
                MethodInfo helper = a.Scalar switch
                {
                    FastScalarKind.String => s_parseStringAttr,
                    FastScalarKind.ByteArray => s_parseByteArrayAttr,
                    FastScalarKind.Uri => s_parseUriAttr,
                    FastScalarKind.Version => s_parseVersionAttr,
                    FastScalarKind.IPAddress => s_parseIPAddressAttr,
                    FastScalarKind.IPEndPoint => s_parseIPEndPointAttr,
                    FastScalarKind.TimeZoneInfo => s_parseTimeZoneInfoAttr,
                    FastScalarKind.CultureInfo => s_parseCultureInfoAttr,
                    FastScalarKind.XmlQualifiedName => s_parseQualifiedNameAttr,
                    FastScalarKind.XmlExpandedName => s_parseExpandedNameAttr,
                    FastScalarKind.DataContractEnum => (a.IsNullableValueType
                        ? s_parseNullableDataContractEnumAttr
                        : s_parseDataContractEnumAttr).MakeGenericMethod(a.ActualType),
                    _ => (a.IsNullableValueType
                        ? s_parseNullableScalarAttr
                        : s_parseScalarAttr).MakeGenericMethod(a.ActualType)
                };

                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldloc, attrValLocal);
                il.Emit(OpCodes.Ldloca, valLocal);
                il.Emit(OpCodes.Call, helper);
                il.Emit(OpCodes.Brfalse, failLabel);

                if (!plan.IsParameterized)
                    EmitStoreToInstance(il, objLocal, valLocal, a.AutoProp, a.ClrField);
            }

            if (nextAttrLocal is not null)
            {
                il.Emit(OpCodes.Ldc_I4, i + 1);
                il.Emit(OpCodes.Stloc, nextAttrLocal);
            }
            il.Emit(OpCodes.Br, attrLoopHead);
        }

        il.MarkLabel(attrLoopDone);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, s_getStructuralError);
        il.Emit(OpCodes.Brtrue, failLabel);
        il.MarkLabel(skipAttrs);
    }

    private static void EmitAttributeDispatch(
        ILGenerator il,
        byte[][] names,
        bool allAsciiNames,
        LocalBuilder nameLocal,
        LocalBuilder namesLocal,
        LocalBuilder? nextExpectedLocal,
        LocalBuilder ignoreCaseLocal,
        Label[] bodyLabels,
        Label unknownLabel)
    {
        int count = names.Length;
        if (nextExpectedLocal is not null)
        {
            Label missSpec = il.DefineLabel();
            il.Emit(OpCodes.Ldloc, nextExpectedLocal);
            il.Emit(OpCodes.Ldc_I4, count);
            il.Emit(OpCodes.Bge_Un, missSpec);

            il.Emit(OpCodes.Ldloc, nameLocal);
            il.Emit(OpCodes.Ldloc, namesLocal);
            il.Emit(OpCodes.Ldloc, nextExpectedLocal);
            il.Emit(OpCodes.Ldelem_Ref);
            il.Emit(OpCodes.Ldloc, ignoreCaseLocal);
            il.Emit(OpCodes.Call, s_spanEqualsTag);
            il.Emit(OpCodes.Brfalse, missSpec);

            il.Emit(OpCodes.Ldloc, nextExpectedLocal);
            il.Emit(OpCodes.Switch, bodyLabels);
            il.MarkLabel(missSpec);
        }

        if (count <= 4)
        {
            for (int i = 0; i < count; i++)
            {
                il.Emit(OpCodes.Ldloc, nameLocal);
                il.Emit(OpCodes.Ldloc, namesLocal);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldloc, ignoreCaseLocal);
                il.Emit(OpCodes.Call, s_spanEqualsTag);
                il.Emit(OpCodes.Brtrue, bodyLabels[i]);
            }
            il.Emit(OpCodes.Br, unknownLabel);
            return;
        }

        // UTF-8 byte length is only invariant under case folding for ASCII names.
        Label useBuckets = il.DefineLabel();
        il.Emit(OpCodes.Ldloc, ignoreCaseLocal);
        il.Emit(OpCodes.Brfalse, useBuckets);
        if (allAsciiNames)
        {
            il.Emit(OpCodes.Ldloc, nameLocal);
            il.Emit(OpCodes.Call, s_isAsciiSpan);
            il.Emit(OpCodes.Brtrue, useBuckets);
        }
        LocalBuilder matchedIdx = il.DeclareLocal(typeof(int));
        il.Emit(OpCodes.Ldloc, namesLocal);
        il.Emit(OpCodes.Ldloc, nameLocal);
        il.Emit(OpCodes.Call, s_matchAttrIgnoreCase);
        il.Emit(OpCodes.Stloc, matchedIdx);
        il.Emit(OpCodes.Ldloc, matchedIdx);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Blt, unknownLabel);
        il.Emit(OpCodes.Ldloc, matchedIdx);
        il.Emit(OpCodes.Switch, bodyLabels);
        il.Emit(OpCodes.Br, unknownLabel);

        il.MarkLabel(useBuckets);
        const int MaxSwitchBuckets = 64;
        int minLen = int.MaxValue;
        int maxLen = 0;
        for (int i = 0; i < count; i++)
        {
            int len = names[i].Length;
            if (len < minLen) minLen = len;
            if (len > maxLen) maxLen = len;
        }

        int tableLen = Math.Min(maxLen - minLen + 1, MaxSwitchBuckets);
        var buckets = new List<int>?[tableLen];
        List<int>? overflow = null;
        for (int i = 0; i < count; i++)
        {
            int delta = names[i].Length - minLen;
            if (delta < tableLen)
                (buckets[delta] ??= []).Add(i);
            else
                (overflow ??= []).Add(i);
        }

        var bucketLabels = new Label[tableLen];
        for (int b = 0; b < tableLen; b++)
            bucketLabels[b] = buckets[b] is not null ? il.DefineLabel() : unknownLabel;

        il.Emit(OpCodes.Ldloca, nameLocal);
        il.Emit(OpCodes.Call, s_spanLength);
        if (minLen != 0)
        {
            il.Emit(OpCodes.Ldc_I4, minLen);
            il.Emit(OpCodes.Sub);
        }
        il.Emit(OpCodes.Switch, bucketLabels);

        if (overflow is not null)
        {
            for (int k = 0; k < overflow.Count; k++)
            {
                int idx = overflow[k];
                il.Emit(OpCodes.Ldloc, nameLocal);
                il.Emit(OpCodes.Ldloc, namesLocal);
                il.Emit(OpCodes.Ldc_I4, idx);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldloc, ignoreCaseLocal);
                il.Emit(OpCodes.Call, s_spanEqualsTag);
                il.Emit(OpCodes.Brtrue, bodyLabels[idx]);
            }
        }
        il.Emit(OpCodes.Br, unknownLabel);

        for (int b = 0; b < tableLen; b++)
        {
            if (buckets[b] is not { } indices) continue;
            il.MarkLabel(bucketLabels[b]);
            for (int k = 0; k < indices.Count; k++)
            {
                int idx = indices[k];
                il.Emit(OpCodes.Ldloc, nameLocal);
                il.Emit(OpCodes.Ldloc, namesLocal);
                il.Emit(OpCodes.Ldc_I4, idx);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldloc, ignoreCaseLocal);
                il.Emit(OpCodes.Call, s_spanEqualsTag);
                il.Emit(OpCodes.Brtrue, bodyLabels[idx]);
            }
            il.Emit(OpCodes.Br, unknownLabel);
        }
    }

    private static void EmitElementDispatch(
        ILGenerator il,
        FastReadPlan plan,
        LocalBuilder localNameLocal,
        LocalBuilder elemNsLocal,
        LocalBuilder namesLocal,
        LocalBuilder? elemNamespacesLocal,
        LocalBuilder? nextExpectedLocal,
        LocalBuilder ignoreCaseLocal,
        Label[] bodyLabels,
        Label unknownLabel)
    {
        FastReadProp[] elems = plan.Elements;
        int count = elems.Length;

        if (nextExpectedLocal is not null)
        {
            Label missSpec = il.DefineLabel();
            il.Emit(OpCodes.Ldloc, nextExpectedLocal);
            il.Emit(OpCodes.Ldc_I4, count);
            il.Emit(OpCodes.Bge_Un, missSpec);

            il.Emit(OpCodes.Ldloc, localNameLocal);
            il.Emit(OpCodes.Ldloc, namesLocal);
            il.Emit(OpCodes.Ldloc, nextExpectedLocal);
            il.Emit(OpCodes.Ldelem_Ref);
            il.Emit(OpCodes.Ldloc, ignoreCaseLocal);
            il.Emit(OpCodes.Call, s_spanEqualsTag);
            il.Emit(OpCodes.Brfalse, missSpec);

            if (plan.AllEmptyElementNamespaces)
            {
                il.Emit(OpCodes.Ldloc, elemNsLocal);
                il.Emit(OpCodes.Brtrue, missSpec);
            }
            else
            {
                il.Emit(OpCodes.Ldloc, elemNsLocal);
                il.Emit(OpCodes.Ldloc, elemNamespacesLocal!);
                il.Emit(OpCodes.Ldloc, nextExpectedLocal);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Call, s_nsEquals);
                il.Emit(OpCodes.Brfalse, missSpec);
            }

            il.Emit(OpCodes.Ldloc, nextExpectedLocal);
            il.Emit(OpCodes.Switch, bodyLabels);
            il.MarkLabel(missSpec);
        }

        if (count <= 4)
        {
            for (int i = 0; i < count; i++)
                EmitSingleElementCheck(il, elems[i], i, localNameLocal, elemNsLocal, namesLocal, ignoreCaseLocal, bodyLabels[i]);
            il.Emit(OpCodes.Br, unknownLabel);
            return;
        }

        // UTF-8 byte length is only invariant under case folding for ASCII names.
        Label useBuckets = il.DefineLabel();
        il.Emit(OpCodes.Ldloc, ignoreCaseLocal);
        il.Emit(OpCodes.Brfalse, useBuckets);
        if (plan.AllAsciiElementNames)
        {
            il.Emit(OpCodes.Ldloc, localNameLocal);
            il.Emit(OpCodes.Call, s_isAsciiSpan);
            il.Emit(OpCodes.Brtrue, useBuckets);
        }
        LocalBuilder matchedIdx = il.DeclareLocal(typeof(int));
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, s_elementsField);
        il.Emit(OpCodes.Ldloc, localNameLocal);
        il.Emit(OpCodes.Ldloc, elemNsLocal);
        il.Emit(OpCodes.Call, s_matchElemIgnoreCase);
        il.Emit(OpCodes.Stloc, matchedIdx);
        il.Emit(OpCodes.Ldloc, matchedIdx);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Blt, unknownLabel);
        il.Emit(OpCodes.Ldloc, matchedIdx);
        il.Emit(OpCodes.Switch, bodyLabels);
        il.Emit(OpCodes.Br, unknownLabel);

        il.MarkLabel(useBuckets);
        const int MaxSwitchBuckets = 64;
        int minLen = int.MaxValue;
        int maxLen = 0;
        for (int i = 0; i < count; i++)
        {
            int len = elems[i].NameUtf8.Length;
            if (len < minLen) minLen = len;
            if (len > maxLen) maxLen = len;
        }

        int tableLen = Math.Min(maxLen - minLen + 1, MaxSwitchBuckets);
        var buckets = new List<int>?[tableLen];
        List<int>? overflow = null;
        for (int i = 0; i < count; i++)
        {
            int delta = elems[i].NameUtf8.Length - minLen;
            if (delta < tableLen)
                (buckets[delta] ??= []).Add(i);
            else
                (overflow ??= []).Add(i);
        }

        var bucketLabels = new Label[tableLen];
        for (int b = 0; b < tableLen; b++)
            bucketLabels[b] = buckets[b] is not null ? il.DefineLabel() : unknownLabel;

        il.Emit(OpCodes.Ldloca, localNameLocal);
        il.Emit(OpCodes.Call, s_spanLength);
        if (minLen != 0)
        {
            il.Emit(OpCodes.Ldc_I4, minLen);
            il.Emit(OpCodes.Sub);
        }
        il.Emit(OpCodes.Switch, bucketLabels);

        if (overflow is not null)
        {
            for (int k = 0; k < overflow.Count; k++)
            {
                int idx = overflow[k];
                EmitSingleElementCheck(il, elems[idx], idx, localNameLocal, elemNsLocal, namesLocal, ignoreCaseLocal, bodyLabels[idx]);
            }
        }
        il.Emit(OpCodes.Br, unknownLabel);

        for (int b = 0; b < tableLen; b++)
        {
            if (buckets[b] is not { } indices) continue;
            il.MarkLabel(bucketLabels[b]);
            for (int k = 0; k < indices.Count; k++)
            {
                int idx = indices[k];
                EmitSingleElementCheck(il, elems[idx], idx, localNameLocal, elemNsLocal, namesLocal, ignoreCaseLocal, bodyLabels[idx]);
            }
            il.Emit(OpCodes.Br, unknownLabel);
        }
    }

    private static void EmitSingleElementCheck(
        ILGenerator il,
        FastReadProp p,
        int index,
        LocalBuilder localNameLocal,
        LocalBuilder elemNsLocal,
        LocalBuilder namesLocal,
        LocalBuilder ignoreCaseLocal,
        Label matchLabel)
    {
        Label next = il.DefineLabel();
        il.Emit(OpCodes.Ldloc, localNameLocal);
        il.Emit(OpCodes.Ldloc, namesLocal);
        il.Emit(OpCodes.Ldc_I4, index);
        il.Emit(OpCodes.Ldelem_Ref);
        il.Emit(OpCodes.Ldloc, ignoreCaseLocal);
        il.Emit(OpCodes.Call, s_spanEqualsTag);
        il.Emit(OpCodes.Brfalse, next);

        if (p.NamespaceUri.Length == 0)
        {
            il.Emit(OpCodes.Ldloc, elemNsLocal);
            il.Emit(OpCodes.Brtrue, next);
        }
        else
        {
            il.Emit(OpCodes.Ldloc, elemNsLocal);
            il.Emit(OpCodes.Ldstr, p.NamespaceUri);
            il.Emit(OpCodes.Call, s_nsEquals);
            il.Emit(OpCodes.Brfalse, next);
        }

        il.Emit(OpCodes.Br, matchLabel);
        il.MarkLabel(next);
    }

    private static MethodInfo? GetCompiledScalarReader(FastScalarKind kind) => kind switch
    {
        FastScalarKind.String => s_readStringElem,
        FastScalarKind.Boolean => s_readBoolElem,
        FastScalarKind.Byte => s_readByteElem,
        FastScalarKind.SByte => s_readSByteElem,
        FastScalarKind.Int16 => s_readInt16Elem,
        FastScalarKind.UInt16 => s_readUInt16Elem,
        FastScalarKind.Int32 => s_readInt32Elem,
        FastScalarKind.UInt32 => s_readUInt32Elem,
        FastScalarKind.Int64 => s_readInt64Elem,
        FastScalarKind.UInt64 => s_readUInt64Elem,
        FastScalarKind.Double => s_readDoubleElem,
        FastScalarKind.Single => s_readSingleElem,
        FastScalarKind.Decimal => s_readDecimalElem,
        FastScalarKind.DateTime => s_readDateTimeElem,
        FastScalarKind.DateTimeOffset => s_readDateTimeOffsetElem,
        FastScalarKind.DataContractDateTimeOffset => s_readDcDateTimeOffsetElem,
        FastScalarKind.TimeSpan => s_readTimeSpanElem,
        FastScalarKind.Guid => s_readGuidElem,
        FastScalarKind.ByteArray => s_readByteArrayElem,
        FastScalarKind.Char => s_readCharElem,
        FastScalarKind.Half => s_readHalfElem,
        FastScalarKind.Int128 => s_readInt128Elem,
        FastScalarKind.UInt128 => s_readUInt128Elem,
        FastScalarKind.DateOnly => s_readDateOnlyElem,
        FastScalarKind.TimeOnly => s_readTimeOnlyElem,
        FastScalarKind.XmlHexBinary => s_readHexBinaryElem,
        FastScalarKind.MemoryByte => s_readMemoryByteElem,
        FastScalarKind.ReadOnlyMemoryByte => s_readReadOnlyMemoryByteElem,
        FastScalarKind.Uri => s_readUriElem,
        FastScalarKind.Version => s_readVersionElem,
        FastScalarKind.BigInteger => s_readBigIntegerElem,
        FastScalarKind.Rune => s_readRuneElem,
        FastScalarKind.IPAddress => s_readIPAddressElem,
        FastScalarKind.IPNetwork => s_readIPNetworkElem,
        FastScalarKind.IPEndPoint => s_readIPEndPointElem,
        FastScalarKind.TimeZoneInfo => s_readTimeZoneInfoElem,
        FastScalarKind.CultureInfo => s_readCultureInfoElem,
        FastScalarKind.Complex => s_readComplexElem,
        FastScalarKind.ArraySegmentByte => s_readArraySegmentByteElem,
        FastScalarKind.XmlQualifiedName => s_readQualifiedNameElem,
        FastScalarKind.XmlExpandedName => s_readExpandedNameElem,
        _ => null
    };

    // -------------------------------------------------------------------------
    // Typed Element & Collection Helpers (Called by Compiled & Interpreted Paths)
    // -------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool SpanEqualsTag(ReadOnlySpan<byte> span, byte[] expected, bool ignoreCase) =>
        ignoreCase
            ? Utf8XmlPrimitives.EqualsIgnoreCaseAsciiOrUtf8(span, expected)
            : span.SequenceEqual(expected);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsAsciiSpan(ReadOnlySpan<byte> span) =>
        Ascii.IsValid(span);

    private static int MatchAttributeIndexIgnoreCase(byte[][] names, ReadOnlySpan<byte> attrName)
    {
        for (int i = 0; i < names.Length; i++)
        {
            if (Utf8XmlPrimitives.EqualsIgnoreCaseAsciiOrUtf8(attrName, names[i]))
                return i;
        }
        return -1;
    }

    private static int MatchElementIndexIgnoreCase(FastReadProp[] elems, ReadOnlySpan<byte> localName, string? elemNs)
    {
        for (int i = 0; i < elems.Length; i++)
        {
            FastReadProp p = elems[i];
            if (Utf8XmlPrimitives.EqualsIgnoreCaseAsciiOrUtf8(localName, p.NameUtf8) && NamespaceEquals(elemNs, p.NamespaceUri))
                return i;
        }
        return -1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool NamespaceEquals(string? readerNs, string expectedNs) =>
        expectedNs.Length == 0 ? readerNs is null : string.Equals(readerNs, expectedNs, StringComparison.Ordinal);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryParseStringAttr(ref FastXmlReader r, ReadOnlySpan<byte> rawVal, out string value)
    {
        value = r.DecodeAttributeValue(rawVal);
        return !r.StructuralError;
    }

    private static bool TryParseByteArrayAttr(ref FastXmlReader r, ReadOnlySpan<byte> rawVal, out byte[]? value)
    {
        string text = r.DecodeAttributeValue(rawVal);
        if (r.StructuralError) { value = null; return false; }
        try
        {
            value = Convert.FromBase64String(text);
            return true;
        }
        catch (FormatException)
        {
            value = null;
            return false;
        }
    }

    private static bool TryParseUriAttr(ref FastXmlReader r, ReadOnlySpan<byte> rawVal, out Uri? value)
    {
        string text = r.DecodeAttributeValue(rawVal);
        if (r.StructuralError) { value = null; return false; }
        try
        {
            value = new Uri(text, UriKind.RelativeOrAbsolute);
            return true;
        }
        catch (UriFormatException)
        {
            value = null;
            return false;
        }
    }

    private static bool TryParseVersionAttr(ref FastXmlReader r, ReadOnlySpan<byte> rawVal, out Version? value)
    {
        if (XmlByteScan.IndexOfAttributeSpecial(rawVal) < 0)
        {
            value = null;
            ReadOnlySpan<byte> trimmed = rawVal.Trim((byte)' ');
            return !trimmed.IsEmpty &&
                   Ascii.IsValid(trimmed) &&
                   Utf8XmlPrimitives.HasNoForbiddenXmlBytes(trimmed) &&
                   Version.TryParse(trimmed, out value);
        }
        string text = r.DecodeAttributeValue(rawVal);
        if (r.StructuralError) { value = null; return false; }
        return Version.TryParse(text, out value);
    }

    private static bool TryParseIPAddressAttr(ref FastXmlReader r, ReadOnlySpan<byte> rawVal, out IPAddress? value)
    {
        if (XmlByteScan.IndexOfAttributeSpecial(rawVal) < 0)
            return ScalarExtended.TryParseStrictIPAddressUtf8(rawVal.Trim((byte)' '), out value);
        string text = r.DecodeAttributeValue(rawVal);
        if (r.StructuralError) { value = null; return false; }
        return FastScalar.TryParseIPAddress(text, out value);
    }

    private static bool TryParseIPEndPointAttr(ref FastXmlReader r, ReadOnlySpan<byte> rawVal, out IPEndPoint? value)
    {
        if (XmlByteScan.IndexOfAttributeSpecial(rawVal) < 0)
            return FastScalar.TryParseIPEndPointUtf8(rawVal.Trim((byte)' '), out value);
        string text = r.DecodeAttributeValue(rawVal);
        if (r.StructuralError) { value = null; return false; }
        return FastScalar.TryParseIPEndPoint(text, out value);
    }

    private static bool TryParseTimeZoneInfoAttr(ref FastXmlReader r, ReadOnlySpan<byte> rawVal, out TimeZoneInfo? value)
    {
        if (XmlByteScan.IndexOfAttributeSpecial(rawVal) < 0)
            return FastScalar.TryParseTimeZoneInfoUtf8(rawVal.Trim((byte)' '), out value);
        string text = r.DecodeAttributeValue(rawVal);
        if (r.StructuralError) { value = null; return false; }
        return FastScalar.TryParseTimeZoneInfo(text, out value);
    }

    private static bool TryParseCultureInfoAttr(ref FastXmlReader r, ReadOnlySpan<byte> rawVal, out CultureInfo? value)
    {
        if (XmlByteScan.IndexOfAttributeSpecial(rawVal) < 0)
        {
            if (rawVal.IsEmpty) { value = CultureInfo.InvariantCulture; return true; }
            return FastScalar.TryParseCultureInfoUtf8(rawVal.Trim((byte)' '), out value);
        }
        string text = r.DecodeAttributeValue(rawVal);
        if (r.StructuralError) { value = null; return false; }
        return FastScalar.TryParseCultureInfo(text, out value);
    }

    private static bool TryParseQualifiedNameAttr(ref FastXmlReader r, ReadOnlySpan<byte> rawVal, out XmlQualifiedName? value)
    {
        if (XmlByteScan.IndexOfAttributeSpecial(rawVal) < 0)
            return r.TryParseQualifiedNameInScope(rawVal, out value);
        string text = r.DecodeAttributeValue(rawVal);
        if (r.StructuralError) { value = null; return false; }
        return r.TryParseQualifiedNameInScope(text, out value);
    }

    private static bool TryParseExpandedNameAttr(ref FastXmlReader r, ReadOnlySpan<byte> rawVal, out XmlExpandedName? value)
    {
        if (XmlByteScan.IndexOfAttributeSpecial(rawVal) < 0)
            return r.TryParseExpandedNameInScope(rawVal, out value);
        string text = r.DecodeAttributeValue(rawVal);
        if (r.StructuralError) { value = null; return false; }
        return r.TryParseExpandedNameInScope(text, out value);
    }

    private static bool TryParseDataContractEnumAttr<T>(ref FastXmlReader r, ReadOnlySpan<byte> rawVal, out T value)
        where T : struct
    {
        if (XmlByteScan.IndexOfAttributeSpecial(rawVal) < 0)
            return DataContractFastEnum.TryParseUtf8(rawVal, out value);
        string text = r.DecodeAttributeValue(rawVal);
        if (r.StructuralError) { value = default; return false; }
        return DataContractFastEnum.TryParseText(text, out value);
    }

    private static bool TryParseNullableDataContractEnumAttr<T>(ref FastXmlReader r, ReadOnlySpan<byte> rawVal, out T? value)
        where T : struct
    {
        if (!TryParseDataContractEnumAttr(ref r, rawVal, out T inner))
        {
            value = null;
            return false;
        }
        value = inner;
        return true;
    }

    private static bool TryParseNullableScalarAttr<T>(ref FastXmlReader r, ReadOnlySpan<byte> rawVal, out T? value)
        where T : struct
    {
        if (!TryParseScalarAttr(ref r, rawVal, out T inner))
        {
            value = null;
            return false;
        }
        value = inner;
        return true;
    }

    private static bool TryParseScalarAttr<T>(ref FastXmlReader r, ReadOnlySpan<byte> rawVal, out T value)
        where T : struct
    {
        if (XmlByteScan.IndexOfAttributeSpecial(rawVal) < 0)
        {
            if (typeof(T).IsEnum)
                return Scalar.TryParseAllEnumUtf8(rawVal, out value);

            if (typeof(T) == typeof(Rune))
            {
                if (rawVal.Length is > 0 and <= 4 &&
                    Rune.DecodeFromUtf8(rawVal, out Rune rn, out int consumed) == OperationStatus.Done &&
                    consumed == rawVal.Length &&
                    Utf8XmlPrimitives.IsXmlChar(rn.Value))
                {
                    value = (T)(object)rn;
                    return true;
                }
                value = default;
                return false;
            }
            if (typeof(T) == typeof(BigInteger))
            {
                bool ok = FastScalar.TryParseBigIntegerUtf8(rawVal, out BigInteger bi);
                value = (T)(object)bi;
                return ok;
            }

            ReadOnlySpan<byte> trimmed = rawVal.Trim((byte)' ');
            if (typeof(T) == typeof(ArraySegment<byte>))
            {
                if (trimmed.IsEmpty)
                {
                    value = (T)(object)new ArraySegment<byte>([]);
                    return true;
                }
                bool ok = trimmed.Contains((byte)' ')
                    ? FastXmlReader.TryDecodeStrictSpacedBase64Utf8(trimmed, out byte[] bytes)
                    : FastXmlReader.TryDecodeStrictCompactBase64Utf8(trimmed, out bytes);
                value = ok ? (T)(object)new ArraySegment<byte>(bytes) : default;
                return ok;
            }
            if (typeof(T) == typeof(XmlHexBinary))
            {
                if (!FastXmlReader.TryDecodeHexUtf8(trimmed, out byte[] hexBytes))
                {
                    value = default;
                    return false;
                }
                value = (T)(object)new XmlHexBinary(hexBytes);
                return true;
            }
            if (typeof(T) == typeof(Memory<byte>))
            {
                // Decode non-empty Base64 via UTF-16 string path below (handles internal spaces identically to Convert.FromBase64String).
                if (trimmed.IsEmpty)
                {
                    value = (T)(object)new Memory<byte>(Array.Empty<byte>());
                    return true;
                }
            }
            else if (typeof(T) == typeof(ReadOnlyMemory<byte>))
            {
                if (trimmed.IsEmpty)
                {
                    value = (T)(object)new ReadOnlyMemory<byte>(Array.Empty<byte>());
                    return true;
                }
            }
            else
            {
                if (trimmed.IsEmpty) { value = default; return false; }

                if (typeof(T) == typeof(bool)) { bool ok = XmlScalar.TryParseBoolean(trimmed, out bool v); value = (T)(object)v; return ok; }
                if (typeof(T) == typeof(byte)) { bool ok = Utf8Parser.TryParse(trimmed, out byte v, out int c) && c == trimmed.Length; value = (T)(object)v; return ok; }
                if (typeof(T) == typeof(sbyte)) { bool ok = Utf8Parser.TryParse(trimmed, out sbyte v, out int c) && c == trimmed.Length; value = (T)(object)v; return ok; }
                if (typeof(T) == typeof(short)) { bool ok = Utf8Parser.TryParse(trimmed, out short v, out int c) && c == trimmed.Length; value = (T)(object)v; return ok; }
                if (typeof(T) == typeof(ushort)) { bool ok = Utf8Parser.TryParse(trimmed, out ushort v, out int c) && c == trimmed.Length; value = (T)(object)v; return ok; }
                if (typeof(T) == typeof(char))
                {
                    ushort u16 = 0;
                    bool ok = trimmed[0] != (byte)'+' && Utf8Parser.TryParse(trimmed, out u16, out int c) && c == trimmed.Length;
                    value = (T)(object)(char)u16;
                    return ok;
                }
                if (typeof(T) == typeof(int)) { bool ok = Utf8Parser.TryParse(trimmed, out int v, out int c) && c == trimmed.Length; value = (T)(object)v; return ok; }
                if (typeof(T) == typeof(uint)) { bool ok = Utf8Parser.TryParse(trimmed, out uint v, out int c) && c == trimmed.Length; value = (T)(object)v; return ok; }
                if (typeof(T) == typeof(long)) { bool ok = Utf8Parser.TryParse(trimmed, out long v, out int c) && c == trimmed.Length; value = (T)(object)v; return ok; }
                if (typeof(T) == typeof(ulong)) { bool ok = Utf8Parser.TryParse(trimmed, out ulong v, out int c) && c == trimmed.Length; value = (T)(object)v; return ok; }
                if (typeof(T) == typeof(Int128)) { Int128 v = default; bool ok = trimmed[^1] != 0 && Int128.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out v); value = (T)(object)v; return ok; }
                if (typeof(T) == typeof(UInt128)) { UInt128 v = default; bool ok = trimmed[^1] != 0 && UInt128.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out v); value = (T)(object)v; return ok; }
                if (typeof(T) == typeof(Half)) { bool ok = FastXmlReader.TryParseHalfUtf8(trimmed, out Half v); value = (T)(object)v; return ok; }
                if (typeof(T) == typeof(float)) { bool ok = XmlScalar.TryParseSingle(trimmed, out float v); value = (T)(object)v; return ok; }
                if (typeof(T) == typeof(double)) { bool ok = XmlScalar.TryParseDouble(trimmed, out double v); value = (T)(object)v; return ok; }
                if (typeof(T) == typeof(decimal)) { bool ok = XmlScalar.TryParseDecimal(trimmed, out decimal v); value = (T)(object)v; return ok; }
                if (typeof(T) == typeof(DateTime)) { bool ok = ScalarCalendar.TryParseDateTimeUtf8(trimmed, out DateTime v); value = (T)(object)v; return ok; }
                if (typeof(T) == typeof(DateTimeOffset)) { bool ok = ScalarCalendar.TryParseDateTimeOffsetUtf8(trimmed, out DateTimeOffset v); value = (T)(object)v; return ok; }
                if (typeof(T) == typeof(DateOnly)) { bool ok = XmlScalar.TryParseDateOnly(trimmed, out DateOnly v); value = (T)(object)v; return ok; }
                if (typeof(T) == typeof(TimeOnly)) { bool ok = ScalarCalendar.TryParseTimeOnlyUtf8(trimmed, out TimeOnly v); value = (T)(object)v; return ok; }
                if (typeof(T) == typeof(TimeSpan)) { bool ok = ScalarDuration.TryParseUtf8(trimmed, out TimeSpan v); value = (T)(object)v; return ok; }
                if (typeof(T) == typeof(IPNetwork)) { bool ok = ScalarExtended.TryParseIPNetworkUtf8(trimmed, out IPNetwork v); value = (T)(object)v; return ok; }
                if (typeof(T) == typeof(Complex)) { bool ok = ScalarExtended.TryParseComplexUtf8(trimmed, out Complex v); value = (T)(object)v; return ok; }
                if (NumericCompat.IsExtendedNumeric(typeof(T)))
                    return NumericCompat.TryParseUtf8(trimmed, out value);
                if (typeof(T) == typeof(Guid))
                {
                    if (Utf8Parser.TryParse(trimmed, out Guid g, out int c) && c == trimmed.Length)
                    {
                        value = (T)(object)g;
                        return true;
                    }
                    if (trimmed.Length == 32 && Utf8Parser.TryParse(trimmed, out g, out c, 'N') && c == trimmed.Length)
                    {
                        value = (T)(object)g;
                        return true;
                    }
                    // Allow braced/parenthesized Guid formats via string decode fallback.
                }
                else
                {
                    value = default;
                    return false;
                }
            }
        }

        string text = r.DecodeAttributeValue(rawVal);
        if (r.StructuralError) { value = default; return false; }

        if (typeof(T).IsEnum) return Scalar.TryParseAllEnumText(text, out value);
        if (typeof(T) == typeof(bool)) { bool ok = FastScalar.TryParseBoolean(text, out bool v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(byte)) { bool ok = byte.TryParse(text, UnsignedStyle, NumberFormatInfo.InvariantInfo, out byte v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(sbyte)) { bool ok = sbyte.TryParse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out sbyte v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(short)) { bool ok = short.TryParse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out short v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(ushort)) { bool ok = ushort.TryParse(text, UnsignedStyle, NumberFormatInfo.InvariantInfo, out ushort v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(char)) { bool ok = ushort.TryParse(text, UnsignedStyle, NumberFormatInfo.InvariantInfo, out ushort u16); value = (T)(object)(char)u16; return ok; }
        if (typeof(T) == typeof(int)) { bool ok = int.TryParse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out int v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(uint)) { bool ok = uint.TryParse(text, UnsignedStyle, NumberFormatInfo.InvariantInfo, out uint v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(long)) { bool ok = long.TryParse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out long v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(ulong)) { bool ok = ulong.TryParse(text, UnsignedStyle, NumberFormatInfo.InvariantInfo, out ulong v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(Int128)) { bool ok = Int128.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int128 v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(UInt128)) { bool ok = UInt128.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out UInt128 v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(Half)) { bool ok = FastXmlReader.TryParseHalfText(text, out Half v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(decimal)) { bool ok = decimal.TryParse(text, DecimalStyle, NumberFormatInfo.InvariantInfo, out decimal v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(Guid)) { bool ok = Guid.TryParse(text, out Guid v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(float)) { try { value = (T)(object)Scalar.ParseSingle(text); return true; } catch { value = default; return false; } }
        if (typeof(T) == typeof(double)) { try { value = (T)(object)Scalar.ParseDouble(text); return true; } catch { value = default; return false; } }
        if (typeof(T) == typeof(DateTime)) { try { value = (T)(object)ScalarCalendar.ParseDateTime(text); return true; } catch { value = default; return false; } }
        if (typeof(T) == typeof(DateTimeOffset)) { try { value = (T)(object)ScalarCalendar.ParseDateTimeOffset(text); return true; } catch { value = default; return false; } }
        if (typeof(T) == typeof(DateOnly)) { bool ok = DateOnly.TryParseExact(text.AsSpan().Trim(" \t\r\n"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(TimeOnly)) { try { value = (T)(object)ScalarCalendar.ParseTimeOnly(text); return true; } catch { value = default; return false; } }
        if (typeof(T) == typeof(TimeSpan)) { try { value = (T)(object)ScalarDuration.Parse(text); return true; } catch { value = default; return false; } }
        if (typeof(T) == typeof(XmlHexBinary))
        {
            if (!FastXmlReader.TryDecodeHexText(text, out byte[] hexBytes)) { value = default; return false; }
            value = (T)(object)new XmlHexBinary(hexBytes);
            return true;
        }
        if (typeof(T) == typeof(Memory<byte>))
        {
            try
            {
                value = (T)(object)new Memory<byte>(Convert.FromBase64String(text));
                return true;
            }
            catch (FormatException)
            {
                value = default;
                return false;
            }
        }
        if (typeof(T) == typeof(ReadOnlyMemory<byte>))
        {
            try
            {
                value = (T)(object)new ReadOnlyMemory<byte>(Convert.FromBase64String(text));
                return true;
            }
            catch (FormatException)
            {
                value = default;
                return false;
            }
        }
        if (typeof(T) == typeof(BigInteger)) { bool ok = FastScalar.TryParseBigInteger(text, out BigInteger v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(Rune)) { bool ok = FastScalar.TryParseRune(text, out Rune v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(IPNetwork)) { bool ok = FastScalar.TryParseIPNetwork(text, out IPNetwork v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(Complex)) { bool ok = FastScalar.TryParseComplex(text, out Complex v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(ArraySegment<byte>)) { bool ok = FastScalar.TryParseArraySegmentByte(text, out ArraySegment<byte> v); value = (T)(object)v; return ok; }
        if (NumericCompat.IsExtendedNumeric(typeof(T)))
            return NumericCompat.TryParseValue(text, out value);
        value = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadStringElem(ref FastXmlReader r, out string? value)
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            value = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            value = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { value = null; return false; }
        if (r.IsSelfClosing) { value = ""; return true; }
        value = r.ReadText();
        return !r.StructuralError;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadByteArrayElem(ref FastXmlReader r, out byte[]? value)
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            value = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            value = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { value = null; return false; }
        if (r.IsSelfClosing) { value = Array.Empty<byte>(); return true; }
        if (r.TryReadBase64(out byte[] bytes))
        {
            value = bytes;
            return true;
        }
        value = null;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadBoolElem(ref FastXmlReader r, out bool value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = false;
            return false;
        }
        return r.TryReadBoolean(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadByteElem(ref FastXmlReader r, out byte value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadByte(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadSByteElem(ref FastXmlReader r, out sbyte value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadSByte(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadInt16Elem(ref FastXmlReader r, out short value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadInt16(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadUInt16Elem(ref FastXmlReader r, out ushort value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadUInt16(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadInt32Elem(ref FastXmlReader r, out int value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadInt32(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadUInt32Elem(ref FastXmlReader r, out uint value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadUInt32(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadInt64Elem(ref FastXmlReader r, out long value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadInt64(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadUInt64Elem(ref FastXmlReader r, out ulong value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadUInt64(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadDoubleElem(ref FastXmlReader r, out double value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadDouble(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadSingleElem(ref FastXmlReader r, out float value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadFloat(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadDecimalElem(ref FastXmlReader r, out decimal value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadDecimal(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadDateTimeElem(ref FastXmlReader r, out DateTime value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadDateTime(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadDateTimeOffsetElem(ref FastXmlReader r, out DateTimeOffset value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadDateTimeOffset(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadDataContractDateTimeOffsetElem(ref FastXmlReader r, out DateTimeOffset value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return DataContractFastHelper.TryReadDataContractDateTimeOffset(ref r, out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadNullableDataContractDateTimeOffsetElem(ref FastXmlReader r, out DateTimeOffset? value)
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            value = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            value = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.IsSelfClosing || r.StructuralError || !DataContractFastHelper.TryReadDataContractDateTimeOffset(ref r, out DateTimeOffset inner))
        {
            value = null;
            return false;
        }
        value = inner;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadTimeSpanElem(ref FastXmlReader r, out TimeSpan value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadTimeSpan(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadGuidElem(ref FastXmlReader r, out Guid value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadGuid(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadCharElem(ref FastXmlReader r, out char value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = '\0';
            return false;
        }
        return r.TryReadChar(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadHalfElem(ref FastXmlReader r, out Half value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadHalf(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadInt128Elem(ref FastXmlReader r, out Int128 value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadInt128(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadUInt128Elem(ref FastXmlReader r, out UInt128 value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadUInt128(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadDateOnlyElem(ref FastXmlReader r, out DateOnly value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadDateOnly(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadTimeOnlyElem(ref FastXmlReader r, out TimeOnly value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadTimeOnly(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadHexBinaryElem(ref FastXmlReader r, out XmlHexBinary value)
    {
        if (r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        if (r.IsSelfClosing)
        {
            value = new XmlHexBinary(Array.Empty<byte>());
            return true;
        }
        return r.TryReadHexBinary(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadMemoryByteElem(ref FastXmlReader r, out Memory<byte> value)
    {
        if (r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        if (r.IsSelfClosing)
        {
            value = new Memory<byte>(Array.Empty<byte>());
            return true;
        }
        return r.TryReadMemoryByte(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadReadOnlyMemoryByteElem(ref FastXmlReader r, out ReadOnlyMemory<byte> value)
    {
        if (r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        if (r.IsSelfClosing)
        {
            value = new ReadOnlyMemory<byte>(Array.Empty<byte>());
            return true;
        }
        return r.TryReadReadOnlyMemoryByte(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadUriElem(ref FastXmlReader r, out Uri? value)
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            value = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            value = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { value = null; return false; }
        string raw = r.IsSelfClosing ? string.Empty : r.ReadText();
        if (r.StructuralError) { value = null; return false; }
        try
        {
            value = new Uri(raw, UriKind.RelativeOrAbsolute);
            return true;
        }
        catch (UriFormatException)
        {
            value = null;
            return false;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadVersionElem(ref FastXmlReader r, out Version? value)
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            value = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            value = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.IsSelfClosing || r.StructuralError)
        {
            value = null;
            return false;
        }
        return r.TryReadVersion(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadBigIntegerElem(ref FastXmlReader r, out BigInteger value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadBigInteger(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadRuneElem(ref FastXmlReader r, out Rune value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadRune(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadIPAddressElem(ref FastXmlReader r, out IPAddress? value)
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            value = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            value = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.IsSelfClosing || r.StructuralError)
        {
            value = null;
            return false;
        }
        return r.TryReadIPAddress(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadIPNetworkElem(ref FastXmlReader r, out IPNetwork value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadIPNetwork(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadIPEndPointElem(ref FastXmlReader r, out IPEndPoint? value)
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            value = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            value = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.IsSelfClosing || r.StructuralError)
        {
            value = null;
            return false;
        }
        return r.TryReadIPEndPoint(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadTimeZoneInfoElem(ref FastXmlReader r, out TimeZoneInfo? value)
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            value = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            value = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.IsSelfClosing || r.StructuralError)
        {
            value = null;
            return false;
        }
        return r.TryReadTimeZoneInfo(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadCultureInfoElem(ref FastXmlReader r, out CultureInfo? value)
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            value = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            value = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError)
        {
            value = null;
            return false;
        }
        return r.TryReadCultureInfo(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadComplexElem(ref FastXmlReader r, out Complex value)
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadComplex(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadArraySegmentByteElem(ref FastXmlReader r, out ArraySegment<byte> value)
    {
        if (r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadArraySegmentByte(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadQualifiedNameElem(ref FastXmlReader r, out XmlQualifiedName? value)
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            value = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            value = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError)
        {
            value = null;
            return false;
        }
        return r.TryReadQualifiedName(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadExpandedNameElem(ref FastXmlReader r, out XmlExpandedName? value)
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            value = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            value = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError)
        {
            value = null;
            return false;
        }
        return r.TryReadExpandedName(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadEnumElem<T>(ref FastXmlReader r, out T value)
        where T : struct
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadEnum(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadExtendedEnumElem<T>(ref FastXmlReader r, out T value)
        where T : struct
    {
        if (r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadExtendedEnum(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadDataContractEnumElem<T>(ref FastXmlReader r, out T value)
        where T : struct
    {
        if (r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadDataContractEnum(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadExtendedNumericElem<T>(ref FastXmlReader r, out T value)
        where T : struct
    {
        if (r.IsSelfClosing || r.HasDisallowedRoutineElementAttributes() || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadExtendedNumeric(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadNullableDataContractEnumElem<T>(ref FastXmlReader r, out T? value)
        where T : struct
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            value = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            value = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError || !r.TryReadDataContractEnum(out T inner))
        {
            value = null;
            return false;
        }
        value = inner;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadNullableScalarElem<T>(ref FastXmlReader r, out T? value)
        where T : struct
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            value = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            value = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError || !TryReadScalarValue(ref r, out T inner))
        {
            value = null;
            return false;
        }
        value = inner;
        return true;
    }

    private static bool TryReadStringArrayElem(FastReadProp p, ref FastXmlReader r, out string?[]? result)
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            result = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        if (r.IsSelfClosing) { result = Array.Empty<string?>(); return true; }

        var buf = new PendingBuffer<string?>();
        try
        {
            byte[] itemName = p.ItemNameUtf8;
            string itemNs = p.ItemNamespace;
            while (true)
            {
                if (!r.NextTag(out ReadOnlySpan<byte> tag))
                {
                    if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                    break;
                }
                if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
                if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
                {
                    if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                    continue;
                }
                if (!TryReadStringElem(ref r, out string? s)) { result = null; return false; }
                buf.AddSlot() = s;
            }
            result = buf.Count == 0 ? Array.Empty<string?>() : buf.Span.ToArray();
            return true;
        }
        finally
        {
            buf.Dispose();
        }
    }

    private static bool TryReadNestedElem<TChild>(FastReadPlan childPlan, ref FastXmlReader r, out TChild? result)
        where TChild : class
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            if (r.StructuralError || r.HasDisallowedRoutineElementAttributes()) { result = null; return false; }
            if (childPlan.UnionTable is not null)
            {
                if (!TryResolveNilForChildPlan(childPlan, typeof(TChild), isNullableValueType: false, out object? nilUnion) || !r.TryConsumeNilElementBody())
                {
                    result = null;
                    return false;
                }
                result = (TChild?)nilUnion;
                return true;
            }
            result = null;
            return r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        if (!ReadObjectDispatch(childPlan, ref r, out object? obj))
        {
            result = null;
            return false;
        }
        result = (TChild?)obj;
        return true;
    }

    private static bool TryReadNestedListElem<TItem>(FastReadProp p, FastReadPlan childPlan, ref FastXmlReader r, out List<TItem>? result)
        where TItem : class
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            result = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        var list = new List<TItem>();
        if (r.IsSelfClosing) { result = list; return true; }

        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        bool isSpecial = childPlan.PolymorphicTable is not null || childPlan.UnionTable is not null;
        CompiledObjectReader? compiled = isSpecial ? null : childPlan.CompiledReader;
        if (!isSpecial && compiled is null && Volatile.Read(ref childPlan.CompilationState) != CompilationCompleted && RuntimeFeature.IsDynamicCodeSupported && Interlocked.Increment(ref childPlan.HitCount) >= 2)
            compiled = TryEnsureCompiledReader(childPlan);

        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (r.HasAttributes && r.IsNilElement())
            {
                if (r.StructuralError || r.HasDisallowedRoutineElementAttributes()) { result = null; return false; }
                if (childPlan.UnionTable is not null)
                {
                    if (!TryResolveNilForChildPlan(childPlan, typeof(TItem), isNullableValueType: false, out object? nilUnion) || !r.TryConsumeNilElementBody())
                    {
                        result = null;
                        return false;
                    }
                    list.Add((TItem)nilUnion!);
                    continue;
                }
                if (!r.TryConsumeNilElementBody()) { result = null; return false; }
                list.Add(null!);
                continue;
            }
            if (r.StructuralError) { result = null; return false; }
            object? itemObj = null;
            bool ok = isSpecial
                ? ReadObjectDispatch(childPlan, ref r, out itemObj)
                : compiled is not null
                    ? (r.DiscriminatorMode == FastDiscriminatorMode.XsiType && r.HasAttributes && r.HasXsiTypeAttribute()
                        ? false
                        : compiled(childPlan, ref r, out itemObj))
                    : ReadObjectDispatch(childPlan, ref r, out itemObj);
            if (!ok) { result = null; return false; }
            list.Add((TItem)itemObj!);
        }
        result = list;
        return true;
    }

    private static bool ReadTextPropFromPlanHelper(FastReadPlan plan, object obj, ref FastXmlReader r, ref ulong seenMask) =>
        ReadTextPropHelper(plan.TextProp!, obj, ref r, ref seenMask);

    private static bool TryReadStringTextPropValue(ref FastXmlReader r, out string value)
    {
        if (r.IsSelfClosing)
        {
            value = string.Empty;
            return !r.StructuralError;
        }
        value = r.ReadText();
        return !r.StructuralError;
    }

    private static bool TryReadTextPropBoxedFromPlanHelper(FastReadPlan plan, ref FastXmlReader r, out object? value, ref ulong seenMask)
    {
        FastReadAttr tp = plan.TextProp!;
        if (!TryReadTextPropValueBoxed(tp, ref r, out value))
            return false;
        seenMask |= 1UL << tp.PropIndex;
        return true;
    }

    private static bool ReadTextPropHelper(FastReadAttr tp, object obj, ref FastXmlReader r, ref ulong seenMask)
    {
        if (!TryReadTextPropValueBoxed(tp, ref r, out object? val))
            return false;
        tp.Setter!(obj, val);
        seenMask |= 1UL << tp.PropIndex;
        return true;
    }

    private static bool TryReadTextPropValueBoxed(FastReadAttr tp, ref FastXmlReader r, out object? value)
    {
        if (tp.Scalar == FastScalarKind.ByteArray)
        {
            if (!r.TryReadBase64(out byte[] bytes)) { value = null; return false; }
            value = bytes;
            return true;
        }
        if (tp.Scalar == FastScalarKind.MemoryByte && !tp.IsNullableValueType)
        {
            if (!r.TryReadMemoryByte(out Memory<byte> mem)) { value = null; return false; }
            value = mem;
            return true;
        }
        if (tp.Scalar == FastScalarKind.ReadOnlyMemoryByte && !tp.IsNullableValueType)
        {
            if (!r.TryReadReadOnlyMemoryByte(out ReadOnlyMemory<byte> rom)) { value = null; return false; }
            value = rom;
            return true;
        }
        if (tp.Scalar == FastScalarKind.ArraySegmentByte && !tp.IsNullableValueType)
        {
            if (!r.TryReadArraySegmentByte(out ArraySegment<byte> seg)) { value = null; return false; }
            value = seg;
            return true;
        }
        if (tp.Scalar == FastScalarKind.XmlQualifiedName)
        {
            if (!r.TryReadQualifiedName(out XmlQualifiedName? qn)) { value = null; return false; }
            value = qn;
            return true;
        }
        if (tp.Scalar == FastScalarKind.XmlExpandedName)
        {
            if (!r.TryReadExpandedName(out XmlExpandedName? en)) { value = null; return false; }
            value = en;
            return true;
        }
        if (r.IsSelfClosing)
        {
            if (tp.IsNullableValueType)
            {
                if (r.RespectNullableAnnotations && !tp.IsSetNullable) { value = null; return false; }
                value = null;
                return true;
            }
            return TryParseScalarText(tp.Scalar, tp.ActualType, string.Empty, ref r, out value);
        }
        string raw = r.ReadText();
        if (r.StructuralError) { value = null; return false; }
        if (raw.Length == 0 && tp.IsNullableValueType)
        {
            if (r.RespectNullableAnnotations && !tp.IsSetNullable) { value = null; return false; }
            value = null;
            return true;
        }
        return TryParseScalarText(tp.Scalar, tp.ActualType, raw, ref r, out value);
    }

    private static bool TryReadStringListElem(FastReadProp p, ref FastXmlReader r, out List<string?>? result)
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            result = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        var list = new List<string?>();
        if (r.IsSelfClosing) { result = list; return true; }

        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (!TryReadStringElem(ref r, out string? s)) { result = null; return false; }
            list.Add(s);
        }
        result = list;
        return true;
    }

    private static bool TryReadNestedArrayElem<TItem>(FastReadProp p, FastReadPlan childPlan, ref FastXmlReader r, out TItem[]? result)
        where TItem : class
    {
        if (!TryReadNestedListElem<TItem>(p, childPlan, ref r, out List<TItem>? list))
        {
            result = null;
            return false;
        }
        result = list is null ? null : list.Count == 0 ? [] : list.ToArray();
        return true;
    }

    private static bool TryReadUnwrappedStringItem(ref FastXmlReader r, ref List<string?>? list)
    {
        if (!TryReadStringElem(ref r, out string? s)) return false;
        (list ??= new List<string?>()).Add(s);
        return true;
    }

    private static bool TryReadUnwrappedByteArrayItem(ref FastXmlReader r, ref List<byte[]?>? list)
    {
        if (!TryReadByteArrayElem(ref r, out byte[]? b)) return false;
        (list ??= new List<byte[]?>()).Add(b);
        return true;
    }

    private static bool TryReadUnwrappedUriItem(ref FastXmlReader r, ref List<Uri?>? list)
    {
        if (!TryReadUriElem(ref r, out Uri? u)) return false;
        (list ??= new List<Uri?>()).Add(u);
        return true;
    }

    private static bool TryReadUnwrappedVersionItem(ref FastXmlReader r, ref List<Version?>? list)
    {
        if (!TryReadVersionElem(ref r, out Version? v)) return false;
        (list ??= new List<Version?>()).Add(v);
        return true;
    }

    private static bool TryReadUnwrappedRefScalarItem<T>(ref FastXmlReader r, ref List<T?>? list)
        where T : class
    {
        if (!TryReadRefScalarElem(ref r, out T? item)) return false;
        (list ??= new List<T?>()).Add(item);
        return true;
    }

    private static bool TryReadRefScalarArrayElem<T>(FastReadProp p, ref FastXmlReader r, out T?[]? result)
        where T : class
    {
        if (!TryReadRefScalarListElem<T>(p, ref r, out List<T?>? list)) { result = null; return false; }
        result = list is null ? null : list.Count == 0 ? Array.Empty<T?>() : list.ToArray();
        return true;
    }

    private static bool TryReadRefScalarListElem<T>(FastReadProp p, ref FastXmlReader r, out List<T?>? result)
        where T : class
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            result = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        var list = new List<T?>();
        if (r.IsSelfClosing) { result = list; return true; }

        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (!TryReadRefScalarElem(ref r, out T? item)) { result = null; return false; }
            list.Add(item);
        }
        result = list;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadRefScalarElem<T>(ref FastXmlReader r, out T? value)
        where T : class
    {
        if (typeof(T) == typeof(IPAddress)) { bool ok = TryReadIPAddressElem(ref r, out IPAddress? v); value = (T?)(object?)v; return ok; }
        if (typeof(T) == typeof(IPEndPoint)) { bool ok = TryReadIPEndPointElem(ref r, out IPEndPoint? v); value = (T?)(object?)v; return ok; }
        if (typeof(T) == typeof(TimeZoneInfo)) { bool ok = TryReadTimeZoneInfoElem(ref r, out TimeZoneInfo? v); value = (T?)(object?)v; return ok; }
        if (typeof(T) == typeof(CultureInfo)) { bool ok = TryReadCultureInfoElem(ref r, out CultureInfo? v); value = (T?)(object?)v; return ok; }
        if (typeof(T) == typeof(XmlQualifiedName)) { bool ok = TryReadQualifiedNameElem(ref r, out XmlQualifiedName? v); value = (T?)(object?)v; return ok; }
        if (typeof(T) == typeof(XmlExpandedName)) { bool ok = TryReadExpandedNameElem(ref r, out XmlExpandedName? v); value = (T?)(object?)v; return ok; }
        value = null;
        return false;
    }

    private static bool TryReadUnwrappedScalarItem<T>(ref FastXmlReader r, ref List<T>? list)
        where T : struct
    {
        if (!TryReadScalarValue(ref r, out T v)) return false;
        (list ??= new List<T>()).Add(v);
        return true;
    }

    private static bool TryReadUnwrappedDataContractEnumItem<T>(ref FastXmlReader r, ref List<T>? list)
        where T : struct
    {
        if (!TryReadDataContractEnumElem(ref r, out T v)) return false;
        (list ??= new List<T>()).Add(v);
        return true;
    }

    private static bool TryReadUnwrappedNullableScalarItem<T>(ref FastXmlReader r, ref List<T?>? list)
        where T : struct
    {
        if (r.HasDisallowedRoutineElementAttributes()) return false;
        if (r.HasAttributes && r.IsNilElement())
        {
            if (r.StructuralError || !r.TryConsumeNilElementBody()) return false;
            (list ??= new List<T?>()).Add(null);
            return true;
        }
        if (r.StructuralError || !TryReadScalarValue(ref r, out T v)) return false;
        (list ??= new List<T?>()).Add(v);
        return true;
    }

    private static bool TryReadUnwrappedNullableDataContractEnumItem<T>(ref FastXmlReader r, ref List<T?>? list)
        where T : struct
    {
        if (!TryReadNullableDataContractEnumElem(ref r, out T? v)) return false;
        (list ??= new List<T?>()).Add(v);
        return true;
    }

    private static bool TryReadUnwrappedDataContractDateTimeOffsetItem(ref FastXmlReader r, ref List<DateTimeOffset>? list)
    {
        if (!TryReadDataContractDateTimeOffsetElem(ref r, out DateTimeOffset v)) return false;
        (list ??= new List<DateTimeOffset>()).Add(v);
        return true;
    }

    private static bool TryReadUnwrappedNullableDataContractDateTimeOffsetItem(ref FastXmlReader r, ref List<DateTimeOffset?>? list)
    {
        if (!TryReadNullableDataContractDateTimeOffsetElem(ref r, out DateTimeOffset? v)) return false;
        (list ??= new List<DateTimeOffset?>()).Add(v);
        return true;
    }

    private static bool TryReadUriArrayElem(FastReadProp p, ref FastXmlReader r, out Uri?[]? result)
    {
        if (!TryReadUriListElem(p, ref r, out List<Uri?>? list)) { result = null; return false; }
        result = list is null ? null : list.Count == 0 ? Array.Empty<Uri?>() : list.ToArray();
        return true;
    }

    private static bool TryReadUriListElem(FastReadProp p, ref FastXmlReader r, out List<Uri?>? result)
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            result = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        var list = new List<Uri?>();
        if (r.IsSelfClosing) { result = list; return true; }

        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (!TryReadUriElem(ref r, out Uri? u)) { result = null; return false; }
            list.Add(u);
        }
        result = list;
        return true;
    }

    private static bool TryReadVersionArrayElem(FastReadProp p, ref FastXmlReader r, out Version?[]? result)
    {
        if (!TryReadVersionListElem(p, ref r, out List<Version?>? list)) { result = null; return false; }
        result = list is null ? null : list.Count == 0 ? Array.Empty<Version?>() : list.ToArray();
        return true;
    }

    private static bool TryReadVersionListElem(FastReadProp p, ref FastXmlReader r, out List<Version?>? result)
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            result = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        var list = new List<Version?>();
        if (r.IsSelfClosing) { result = list; return true; }

        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (!TryReadVersionElem(ref r, out Version? v)) { result = null; return false; }
            list.Add(v);
        }
        result = list;
        return true;
    }

    private static bool TryReadDataContractEnumArrayElem<T>(FastReadProp p, ref FastXmlReader r, out T[]? result)
        where T : struct
    {
        if (!TryReadDataContractEnumListElem<T>(p, ref r, out List<T>? list)) { result = null; return false; }
        result = list is null ? null : list.Count == 0 ? Array.Empty<T>() : list.ToArray();
        return true;
    }

    private static bool TryReadDataContractEnumListElem<T>(FastReadProp p, ref FastXmlReader r, out List<T>? result)
        where T : struct
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            result = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        var list = new List<T>();
        if (r.IsSelfClosing) { result = list; return true; }

        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (!TryReadDataContractEnumElem(ref r, out T item)) { result = null; return false; }
            list.Add(item);
        }
        result = list;
        return true;
    }

    private static bool TryReadNullableDataContractEnumArrayElem<T>(FastReadProp p, ref FastXmlReader r, out T?[]? result)
        where T : struct
    {
        if (!TryReadNullableDataContractEnumListElem<T>(p, ref r, out List<T?>? list)) { result = null; return false; }
        result = list is null ? null : list.Count == 0 ? Array.Empty<T?>() : list.ToArray();
        return true;
    }

    private static bool TryReadNullableDataContractEnumListElem<T>(FastReadProp p, ref FastXmlReader r, out List<T?>? result)
        where T : struct
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            result = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        var list = new List<T?>();
        if (r.IsSelfClosing) { result = list; return true; }

        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (!TryReadNullableDataContractEnumElem(ref r, out T? item)) { result = null; return false; }
            list.Add(item);
        }
        result = list;
        return true;
    }

    private static bool TryReadDataContractDateTimeOffsetArrayElem(FastReadProp p, ref FastXmlReader r, out DateTimeOffset[]? result)
    {
        if (!TryReadDataContractDateTimeOffsetListElem(p, ref r, out List<DateTimeOffset>? list)) { result = null; return false; }
        result = list is null ? null : list.Count == 0 ? Array.Empty<DateTimeOffset>() : list.ToArray();
        return true;
    }

    private static bool TryReadDataContractDateTimeOffsetListElem(FastReadProp p, ref FastXmlReader r, out List<DateTimeOffset>? result)
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            result = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        var list = new List<DateTimeOffset>();
        if (r.IsSelfClosing) { result = list; return true; }

        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (!TryReadDataContractDateTimeOffsetElem(ref r, out DateTimeOffset item)) { result = null; return false; }
            list.Add(item);
        }
        result = list;
        return true;
    }

    private static bool TryReadNullableDataContractDateTimeOffsetArrayElem(FastReadProp p, ref FastXmlReader r, out DateTimeOffset?[]? result)
    {
        if (!TryReadNullableDataContractDateTimeOffsetListElem(p, ref r, out List<DateTimeOffset?>? list)) { result = null; return false; }
        result = list is null ? null : list.Count == 0 ? Array.Empty<DateTimeOffset?>() : list.ToArray();
        return true;
    }

    private static bool TryReadNullableDataContractDateTimeOffsetListElem(FastReadProp p, ref FastXmlReader r, out List<DateTimeOffset?>? result)
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            result = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        var list = new List<DateTimeOffset?>();
        if (r.IsSelfClosing) { result = list; return true; }

        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (!TryReadNullableDataContractDateTimeOffsetElem(ref r, out DateTimeOffset? item)) { result = null; return false; }
            list.Add(item);
        }
        result = list;
        return true;
    }

    private static bool TryReadByteArrayArrayElem(FastReadProp p, ref FastXmlReader r, out byte[]?[]? result)
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            result = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        if (r.IsSelfClosing) { result = Array.Empty<byte[]?>(); return true; }

        var buf = new PendingBuffer<byte[]?>();
        try
        {
            byte[] itemName = p.ItemNameUtf8;
            string itemNs = p.ItemNamespace;
            while (true)
            {
                if (!r.NextTag(out ReadOnlySpan<byte> tag))
                {
                    if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                    break;
                }
                if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
                if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
                {
                    if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                    continue;
                }
                if (!TryReadByteArrayElem(ref r, out byte[]? b)) { result = null; return false; }
                buf.AddSlot() = b;
            }
            result = buf.Count == 0 ? Array.Empty<byte[]?>() : buf.Span.ToArray();
            return true;
        }
        finally
        {
            buf.Dispose();
        }
    }

    private static bool TryReadByteArrayListElem(FastReadProp p, ref FastXmlReader r, out List<byte[]?>? result)
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            result = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        var list = new List<byte[]?>();
        if (r.IsSelfClosing) { result = list; return true; }

        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (!TryReadByteArrayElem(ref r, out byte[]? b)) { result = null; return false; }
            list.Add(b);
        }
        result = list;
        return true;
    }

    private static bool TryReadScalarArrayElem<T>(FastReadProp p, ref FastXmlReader r, out T[]? result)
        where T : struct
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            result = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        if (r.IsSelfClosing) { result = Array.Empty<T>(); return true; }

        var buf = new PendingBuffer<T>();
        try
        {
            byte[] itemName = p.ItemNameUtf8;
            string itemNs = p.ItemNamespace;
            while (true)
            {
                if (!r.NextTag(out ReadOnlySpan<byte> tag))
                {
                    if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                    break;
                }
                if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
                if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
                {
                    if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                    continue;
                }
                if (!TryReadScalarValue(ref r, out T item)) { result = null; return false; }
                buf.AddSlot() = item;
            }
            result = buf.Count == 0 ? Array.Empty<T>() : buf.Span.ToArray();
            return true;
        }
        finally
        {
            buf.Dispose();
        }
    }

    private static bool TryReadScalarListElem<T>(FastReadProp p, ref FastXmlReader r, out List<T>? result)
        where T : struct
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            result = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        var list = new List<T>();
        if (r.IsSelfClosing) { result = list; return true; }

        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (!TryReadScalarValue(ref r, out T item)) { result = null; return false; }
            list.Add(item);
        }
        result = list;
        return true;
    }

    private static bool TryReadNullableScalarArrayElem<T>(FastReadProp p, ref FastXmlReader r, out T?[]? result)
        where T : struct
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            result = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        if (r.IsSelfClosing) { result = Array.Empty<T?>(); return true; }

        var buf = new PendingBuffer<T?>();
        try
        {
            byte[] itemName = p.ItemNameUtf8;
            string itemNs = p.ItemNamespace;
            while (true)
            {
                if (!r.NextTag(out ReadOnlySpan<byte> tag))
                {
                    if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                    break;
                }
                if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
                if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
                {
                    if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                    continue;
                }
                if (r.HasDisallowedRoutineElementAttributes())
                {
                    result = null;
                    return false;
                }
                if (r.HasAttributes && r.IsNilElement())
                {
                    if (r.StructuralError || !r.TryConsumeNilElementBody()) { result = null; return false; }
                    buf.AddSlot() = null;
                    continue;
                }
                if (r.StructuralError || !TryReadScalarValue(ref r, out T item)) { result = null; return false; }
                buf.AddSlot() = item;
            }
            result = buf.Count == 0 ? Array.Empty<T?>() : buf.Span.ToArray();
            return true;
        }
        finally
        {
            buf.Dispose();
        }
    }

    private static bool TryReadNullableScalarListElem<T>(FastReadProp p, ref FastXmlReader r, out List<T?>? result)
        where T : struct
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            result = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        var list = new List<T?>();
        if (r.IsSelfClosing) { result = list; return true; }

        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (r.HasDisallowedRoutineElementAttributes())
            {
                result = null;
                return false;
            }
            if (r.HasAttributes && r.IsNilElement())
            {
                if (r.StructuralError || !r.TryConsumeNilElementBody()) { result = null; return false; }
                list.Add(null);
                continue;
            }
            if (r.StructuralError || !TryReadScalarValue(ref r, out T item)) { result = null; return false; }
            list.Add(item);
        }
        result = list;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadScalarValue<T>(ref FastXmlReader r, out T value)
        where T : struct
    {
        if (typeof(T) == typeof(bool)) { bool ok = TryReadBoolElem(ref r, out bool v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(byte)) { bool ok = TryReadByteElem(ref r, out byte v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(sbyte)) { bool ok = TryReadSByteElem(ref r, out sbyte v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(short)) { bool ok = TryReadInt16Elem(ref r, out short v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(ushort)) { bool ok = TryReadUInt16Elem(ref r, out ushort v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(char)) { bool ok = TryReadCharElem(ref r, out char v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(int)) { bool ok = TryReadInt32Elem(ref r, out int v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(uint)) { bool ok = TryReadUInt32Elem(ref r, out uint v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(long)) { bool ok = TryReadInt64Elem(ref r, out long v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(ulong)) { bool ok = TryReadUInt64Elem(ref r, out ulong v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(Int128)) { bool ok = TryReadInt128Elem(ref r, out Int128 v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(UInt128)) { bool ok = TryReadUInt128Elem(ref r, out UInt128 v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(Half)) { bool ok = TryReadHalfElem(ref r, out Half v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(double)) { bool ok = TryReadDoubleElem(ref r, out double v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(float)) { bool ok = TryReadSingleElem(ref r, out float v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(decimal)) { bool ok = TryReadDecimalElem(ref r, out decimal v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(DateTime)) { bool ok = TryReadDateTimeElem(ref r, out DateTime v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(DateTimeOffset)) { bool ok = TryReadDateTimeOffsetElem(ref r, out DateTimeOffset v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(DateOnly)) { bool ok = TryReadDateOnlyElem(ref r, out DateOnly v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(TimeOnly)) { bool ok = TryReadTimeOnlyElem(ref r, out TimeOnly v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(TimeSpan)) { bool ok = TryReadTimeSpanElem(ref r, out TimeSpan v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(Guid)) { bool ok = TryReadGuidElem(ref r, out Guid v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(XmlHexBinary)) { bool ok = TryReadHexBinaryElem(ref r, out XmlHexBinary v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(Memory<byte>)) { bool ok = TryReadMemoryByteElem(ref r, out Memory<byte> v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(ReadOnlyMemory<byte>)) { bool ok = TryReadReadOnlyMemoryByteElem(ref r, out ReadOnlyMemory<byte> v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(BigInteger)) { bool ok = TryReadBigIntegerElem(ref r, out BigInteger v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(Rune)) { bool ok = TryReadRuneElem(ref r, out Rune v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(IPNetwork)) { bool ok = TryReadIPNetworkElem(ref r, out IPNetwork v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(Complex)) { bool ok = TryReadComplexElem(ref r, out Complex v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(ArraySegment<byte>)) { bool ok = TryReadArraySegmentByteElem(ref r, out ArraySegment<byte> v); value = (T)(object)v; return ok; }
        if (typeof(T).IsEnum) return TryReadExtendedEnumElem(ref r, out value);
        if (NumericCompat.IsExtendedNumeric(typeof(T))) return TryReadExtendedNumericElem(ref r, out value);
        value = default;
        return false;
    }

    private static bool TryReadUnwrappedNestedItem<TItem>(FastReadPlan childPlan, ref FastXmlReader r, ref List<TItem>? list)
        where TItem : class
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            if (r.StructuralError || r.HasDisallowedRoutineElementAttributes()) return false;
            if (childPlan.UnionTable is not null)
            {
                if (!TryResolveNilForChildPlan(childPlan, typeof(TItem), isNullableValueType: false, out object? nilUnion) || !r.TryConsumeNilElementBody())
                    return false;
                (list ??= new List<TItem>()).Add((TItem)nilUnion!);
                return true;
            }
            if (!r.TryConsumeNilElementBody()) return false;
            (list ??= new List<TItem>()).Add(null!);
            return true;
        }
        if (r.StructuralError) return false;
        if (!ReadObjectDispatch(childPlan, ref r, out object? itemObj)) return false;
        (list ??= new List<TItem>()).Add((TItem)itemObj!);
        return true;
    }

    private static bool TryReadNestedStructElem<TChild>(FastReadPlan childPlan, ref FastXmlReader r, out TChild result)
        where TChild : struct
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            if (childPlan.UnionTable is not null && !r.StructuralError && !r.HasDisallowedRoutineElementAttributes() &&
                TryResolveNilForChildPlan(childPlan, typeof(TChild), isNullableValueType: false, out object? nilUnion) &&
                r.TryConsumeNilElementBody())
            {
                result = (TChild)nilUnion!;
                return true;
            }
            result = default;
            return false;
        }
        if (r.StructuralError ||
            (childPlan.UnionTable is null && r.DiscriminatorMode == FastDiscriminatorMode.XsiType && r.HasAttributes && r.HasXsiTypeAttribute()))
        {
            result = default;
            return false;
        }
        if (childPlan.UnionTable is not null)
        {
            if (!ReadUnionInterpreted(childPlan, ref r, out object? unionObj))
            {
                result = default;
                return false;
            }
            result = (TChild)unionObj!;
            return true;
        }
        CompiledTypedReader<TChild>? compiled = GetOrCompileTypedStructReader<TChild>(childPlan);
        if (compiled is not null)
            return compiled(childPlan, ref r, out result);
        if (!ReadObjectInterpreted(childPlan, ref r, out object? obj))
        {
            result = default;
            return false;
        }
        result = (TChild)obj!;
        return true;
    }

    private static bool TryReadNestedNullableStructElem<TChild>(FastReadPlan childPlan, ref FastXmlReader r, out TChild? result)
        where TChild : struct
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && !r.HasDisallowedRoutineElementAttributes() && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError ||
            (childPlan.UnionTable is null && r.DiscriminatorMode == FastDiscriminatorMode.XsiType && r.HasAttributes && r.HasXsiTypeAttribute()))
        {
            result = null;
            return false;
        }
        if (childPlan.UnionTable is not null)
        {
            if (!ReadUnionInterpreted(childPlan, ref r, out object? unionObj))
            {
                result = null;
                return false;
            }
            result = (TChild)unionObj!;
            return true;
        }
        CompiledTypedReader<TChild>? compiled = GetOrCompileTypedStructReader<TChild>(childPlan);
        if (compiled is not null)
        {
            if (!compiled(childPlan, ref r, out TChild inner))
            {
                result = null;
                return false;
            }
            result = inner;
            return true;
        }
        if (!ReadObjectInterpreted(childPlan, ref r, out object? obj))
        {
            result = null;
            return false;
        }
        result = (TChild)obj!;
        return true;
    }

    private static bool TryReadNestedStructListElem<TItem>(FastReadProp p, FastReadPlan childPlan, ref FastXmlReader r, out List<TItem>? result)
        where TItem : struct
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            result = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        var list = new List<TItem>();
        if (r.IsSelfClosing) { result = list; return true; }

        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        bool isUnion = childPlan.UnionTable is not null;
        CompiledTypedReader<TItem>? compiled = isUnion ? null : GetOrCompileTypedStructReader<TItem>(childPlan);

        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (r.HasAttributes && r.IsNilElement())
            {
                if (isUnion && !r.StructuralError && !r.HasDisallowedRoutineElementAttributes() &&
                    TryResolveNilForChildPlan(childPlan, typeof(TItem), isNullableValueType: false, out object? nilUnion) &&
                    r.TryConsumeNilElementBody())
                {
                    list.Add((TItem)nilUnion!);
                    continue;
                }
                result = null;
                return false;
            }
            if (r.StructuralError ||
                (!isUnion && r.DiscriminatorMode == FastDiscriminatorMode.XsiType && r.HasAttributes && r.HasXsiTypeAttribute())) { result = null; return false; }
            if (isUnion)
            {
                if (!ReadUnionInterpreted(childPlan, ref r, out object? unionObj)) { result = null; return false; }
                list.Add((TItem)unionObj!);
            }
            else if (compiled is not null)
            {
                if (!compiled(childPlan, ref r, out TItem item)) { result = null; return false; }
                list.Add(item);
            }
            else
            {
                if (!ReadObjectInterpreted(childPlan, ref r, out object? itemObj)) { result = null; return false; }
                list.Add((TItem)itemObj!);
            }
        }
        result = list;
        return true;
    }

    private static bool TryReadNestedNullableStructListElem<TItem>(FastReadProp p, FastReadPlan childPlan, ref FastXmlReader r, out List<TItem?>? result)
        where TItem : struct
    {
        if (r.HasDisallowedRoutineElementAttributes())
        {
            result = null;
            return false;
        }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        var list = new List<TItem?>();
        if (r.IsSelfClosing) { result = list; return true; }

        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        bool isUnion = childPlan.UnionTable is not null;
        CompiledTypedReader<TItem>? compiled = isUnion ? null : GetOrCompileTypedStructReader<TItem>(childPlan);

        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (r.HasAttributes && r.IsNilElement())
            {
                if (r.StructuralError || r.HasDisallowedRoutineElementAttributes() || !r.TryConsumeNilElementBody()) { result = null; return false; }
                list.Add(null);
                continue;
            }
            if (r.StructuralError ||
                (!isUnion && r.DiscriminatorMode == FastDiscriminatorMode.XsiType && r.HasAttributes && r.HasXsiTypeAttribute())) { result = null; return false; }
            if (isUnion)
            {
                if (!ReadUnionInterpreted(childPlan, ref r, out object? unionObj)) { result = null; return false; }
                list.Add((TItem)unionObj!);
            }
            else if (compiled is not null)
            {
                if (!compiled(childPlan, ref r, out TItem item)) { result = null; return false; }
                list.Add(item);
            }
            else
            {
                if (!ReadObjectInterpreted(childPlan, ref r, out object? itemObj)) { result = null; return false; }
                list.Add((TItem)itemObj!);
            }
        }
        result = list;
        return true;
    }

    private static bool TryReadNestedStructArrayElem<TItem>(FastReadProp p, FastReadPlan childPlan, ref FastXmlReader r, out TItem[]? result)
        where TItem : struct
    {
        if (!TryReadNestedStructListElem<TItem>(p, childPlan, ref r, out List<TItem>? list))
        {
            result = null;
            return false;
        }
        result = list is null ? null : list.Count == 0 ? [] : list.ToArray();
        return true;
    }

    private static bool TryReadNestedNullableStructArrayElem<TItem>(FastReadProp p, FastReadPlan childPlan, ref FastXmlReader r, out TItem?[]? result)
        where TItem : struct
    {
        if (!TryReadNestedNullableStructListElem<TItem>(p, childPlan, ref r, out List<TItem?>? list))
        {
            result = null;
            return false;
        }
        result = list is null ? null : list.Count == 0 ? [] : list.ToArray();
        return true;
    }

    private static bool TryReadUnwrappedNestedStructItem<TItem>(FastReadPlan childPlan, ref FastXmlReader r, ref List<TItem>? list)
        where TItem : struct
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            if (childPlan.UnionTable is not null && !r.StructuralError && !r.HasDisallowedRoutineElementAttributes() &&
                TryResolveNilForChildPlan(childPlan, typeof(TItem), isNullableValueType: false, out object? nilUnion) &&
                r.TryConsumeNilElementBody())
            {
                (list ??= new List<TItem>()).Add((TItem)nilUnion!);
                return true;
            }
            return false;
        }
        if (r.StructuralError ||
            (childPlan.UnionTable is null && r.DiscriminatorMode == FastDiscriminatorMode.XsiType && r.HasAttributes && r.HasXsiTypeAttribute())) return false;
        if (childPlan.UnionTable is not null)
        {
            if (!ReadUnionInterpreted(childPlan, ref r, out object? unionObj)) return false;
            (list ??= new List<TItem>()).Add((TItem)unionObj!);
            return true;
        }
        CompiledTypedReader<TItem>? compiled = GetOrCompileTypedStructReader<TItem>(childPlan);
        if (compiled is not null)
        {
            if (!compiled(childPlan, ref r, out TItem item)) return false;
            (list ??= new List<TItem>()).Add(item);
            return true;
        }
        if (!ReadObjectInterpreted(childPlan, ref r, out object? itemObj)) return false;
        (list ??= new List<TItem>()).Add((TItem)itemObj!);
        return true;
    }

    private static bool TryReadUnwrappedNestedNullableStructItem<TItem>(FastReadPlan childPlan, ref FastXmlReader r, ref List<TItem?>? list)
        where TItem : struct
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            if (r.StructuralError || r.HasDisallowedRoutineElementAttributes() || !r.TryConsumeNilElementBody()) return false;
            (list ??= new List<TItem?>()).Add(null);
            return true;
        }
        if (r.StructuralError ||
            (childPlan.UnionTable is null && r.DiscriminatorMode == FastDiscriminatorMode.XsiType && r.HasAttributes && r.HasXsiTypeAttribute())) return false;
        if (childPlan.UnionTable is not null)
        {
            if (!ReadUnionInterpreted(childPlan, ref r, out object? unionObj)) return false;
            (list ??= new List<TItem?>()).Add((TItem)unionObj!);
            return true;
        }
        CompiledTypedReader<TItem>? compiled = GetOrCompileTypedStructReader<TItem>(childPlan);
        if (compiled is not null)
        {
            if (!compiled(childPlan, ref r, out TItem item)) return false;
            (list ??= new List<TItem?>()).Add(item);
            return true;
        }
        if (!ReadObjectInterpreted(childPlan, ref r, out object? itemObj)) return false;
        (list ??= new List<TItem?>()).Add((TItem)itemObj!);
        return true;
    }
}
