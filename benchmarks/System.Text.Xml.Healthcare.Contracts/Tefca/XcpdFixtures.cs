using System.Globalization;

namespace System.Text.Xml.Healthcare.Contracts.Tefca;

/// <summary>Results supported by the synthetic ITI-55 responder.</summary>
public enum XcpdOutcome { Match, NoMatch, UnknownCommunity, Busy }

/// <summary>Independent synthetic directory records for the qualified XCPD exchange.</summary>
public static class XcpdFixtures
{
    public const string Initiator = "2.16.840.1.113883.3.99999.1";
    public const string Responder = "2.16.840.1.113883.3.99999.2";
    public const string Unserved = "2.16.840.1.113883.3.99999.3";
    public const string Authority = "2.16.840.1.113883.3.99999.10";
    private const string V3 = "2.16.840.1.113883.1.6";

    public static XcpdRequest Request(int seed = 1, string target = Responder)
    {
        string key = seed.ToString("D4", CultureInfo.InvariantCulture);
        return new()
        {
            Id = new() { Root = Initiator + ".100", Extension = "MSG-" + key },
            CreationTime = new() { Value = "20260401120000+0000" },
            InteractionId = new() { Root = V3, Extension = "PRPA_IN201305UV02" },
            ProcessingCode = new() { Code = "P" },
            ProcessingModeCode = new() { Code = "T" },
            AcceptAckCode = new() { Code = "AL" },
            Receivers = [Endpoint("RCV", Responder, target)],
            Sender = Endpoint("SND", Initiator, Initiator),
            ControlActProcess = new()
            {
                Code = new() { Code = "PRPA_TE201305UV02", CodeSystem = V3 },
                Authors = [new() { AssignedDevice = new() { Ids = [new() { Root = Initiator + ".9" }] } }],
                QueryByParameter = new()
                {
                    QueryId = new() { Root = Initiator + ".200", Extension = "QRY-" + key },
                    StatusCode = new() { Code = "new" },
                    ResponseModalityCode = new() { Code = "R" },
                    ResponsePriorityCode = new() { Code = "I" },
                    MatchCriterionList = new()
                    {
                        MinimumDegreeMatch = new() { Value = new() { Value = 90 }, SemanticsText = "MinimumDegreeMatch" },
                    },
                    ParameterList = new()
                    {
                        LivingSubjectAdministrativeGender = new()
                        {
                            Value = new() { Code = "F", CodeSystem = "2.16.840.1.113883.5.1" },
                        },
                        LivingSubjectBirthTime = new() { Value = new() { Value = "19850412" } },
                        LivingSubjectIds = [new() { Value = new() { Root = Initiator + ".9", Extension = "LOCAL-" + key } }],
                        LivingSubjectNames =
                        [
                            new() { Value = Name("Alex", "Search" + key) },
                            new() { Value = Name("Alexandra", "Search" + key) },
                        ],
                        MothersMaidenNames =
                        [
                            new() { SemanticsText = "Person.MothersMaidenName", Value = new() { NullFlavor = "UNK" } },
                        ],
                        PatientAddress = new() { Values = [Address("11"), Address("12")] },
                        PatientTelecom = new()
                        {
                            Values = [new() { Use = "HP", Value = "tel:+1-555-010-0000" }, new() { Value = "mailto:alex@example.invalid" }],
                        },
                        PrincipalCareProviderIds = [new() { Value = new() { Root = Initiator + ".4", Extension = "CARE-" + key } }],
                    },
                },
            },
        };
    }

    public static XcpdResponse Response(XcpdRequest request, XcpdOutcome outcome = XcpdOutcome.Match, int seed = 1)
    {
        ArgumentNullException.ThrowIfNull(request);
        XcpdQueryByParameter query = request.ControlActProcess?.QueryByParameter
            ?? throw new ArgumentException("Missing discovery query.", nameof(request));
        string key = seed.ToString("D4", CultureInfo.InvariantCulture);
        string? problem = outcome switch
        {
            XcpdOutcome.UnknownCommunity => "AnswerNotAvailable",
            XcpdOutcome.Busy => "ResponderBusy",
            XcpdOutcome.Match or XcpdOutcome.NoMatch => null,
            _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
        };
        bool found = outcome == XcpdOutcome.Match;
        return new()
        {
            Id = new() { Root = Responder + ".100", Extension = "RSP-" + key },
            CreationTime = new() { Value = "20260401120100+0000" },
            InteractionId = new() { Root = V3, Extension = "PRPA_IN201306UV02" },
            ProcessingCode = new() { Code = "P" },
            ProcessingModeCode = new() { Code = "T" },
            AcceptAckCode = new() { Code = "NE" },
            Receivers = [Endpoint("RCV", Initiator, Initiator)],
            Sender = Endpoint("SND", Responder, Responder),
            Acknowledgement = new()
            {
                TypeCode = new() { Code = problem is null ? "AA" : "AE" },
                TargetMessage = new() { Id = request.Id },
                Details = problem is null ? null :
                [
                    new()
                    {
                        TypeCode = "E",
                        Text = outcome == XcpdOutcome.Busy ? "Service busy" : "Unknown responding community",
                        Locations = outcome == XcpdOutcome.UnknownCommunity
                            ? ["receiver/device/asAgent/representedOrganization/id/@root"] : null,
                    },
                ],
            },
            ControlActProcess = new()
            {
                Code = new() { Code = "PRPA_TE201306UV02", CodeSystem = V3 },
                Subjects = found ? [Match(key)] : null,
                Reasons = problem is null ? null : [Issue(problem)],
                QueryAck = new()
                {
                    QueryId = query.QueryId,
                    StatusCode = new() { Code = problem is null ? "deliveredResponse" : "aborted" },
                    QueryResponseCode = new() { Code = problem is not null ? "AE" : found ? "OK" : "NF" },
                },
                QueryByParameter = query,
            },
        };
    }

    internal static XcpdCommunicationFunction Endpoint(string role, string gateway, string community) => new()
    {
        TypeCode = role,
        Device = new()
        {
            Id = new() { Root = gateway + ".1" },
            AsAgent = new() { RepresentedOrganization = new() { Id = new() { Root = community } } },
        },
    };

    private static XcpdPersonName Name(string given, string family) => new()
    {
        Use = "L",
        Parts =
        [
            new XcpdPrefix { Qualifier = "PR", Text = "Dr" },
            new XcpdGiven { Text = given },
            new XcpdFamily { Qualifier = "BR", Text = family },
            new XcpdDelimiter { Text = "-" },
            new XcpdFamily { Text = "Sample" },
            new XcpdSuffix { Qualifier = "AC", Text = "PhD" },
        ],
    };

    private static XcpdPostalAddress Address(string number) => new()
    {
        Use = "H", HouseNumber = number, StreetAddressLines = ["Synthetic Way"], UnitId = "4",
        City = "Example", County = "Test", State = "MA", PostalCode = "00001", Country = "US",
    };

    private static XcpdResponseSubject Match(string key) => new()
    {
        RegistrationEvent = new()
        {
            StatusCode = new() { Code = "active" },
            Subject1 = new()
            {
                Patient = new()
                {
                    Ids = [new() { Root = Authority, Extension = "MPI-" + key, Displayable = "true" }],
                    StatusCode = new() { Code = "active" },
                    PatientPerson = new()
                    {
                        Names = [Name("Alexandra", "Record" + key), Name("Alex", "Record" + key)],
                        AdministrativeGenderCode = new() { Code = "F", CodeSystem = "2.16.840.1.113883.5.1" },
                        BirthTime = new() { Value = "19850412" },
                        Addresses = [Address("13"), new() { NullFlavor = "UNK" }],
                        OtherIds =
                        [
                            new()
                            {
                                Ids = [new() { Root = Responder + ".9", Extension = "LOCAL-" + key }],
                                ScopingOrganization = new() { Id = new() { Root = Responder } },
                            },
                        ],
                    },
                    SubjectOf1 = new()
                    {
                        QueryMatchObservation = new()
                        {
                            Code = new() { Code = "IHE_PDQ" },
                            Value = new() { Value = 98 },
                        },
                    },
                },
            },
            Custodian = new()
            {
                AssignedEntity = new()
                {
                    Ids = [new() { Root = Responder }],
                    Code = new() { Code = "NotHealthDataLocator", CodeSystem = "1.3.6.1.4.1.19376.1.2.27.2" },
                },
            },
        },
    };

    private static XcpdReason Issue(string code) => new()
    {
        DetectedIssueEvent = new()
        {
            Code = new() { Code = "_ActAdministrativeDetectedIssueManagementCode", CodeSystem = "2.16.840.1.113883.5.4" },
            Mitigations =
            [
                new()
                {
                    DetectedIssueManagement = new()
                    {
                        Code = new() { Code = code, CodeSystem = "1.3.6.1.4.1.19376.1.2.27.3" },
                    },
                },
            ],
        },
    };
}
