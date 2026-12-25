namespace CoreXml.FSharp.Tests

open System
open System.Collections.Generic
open System.IO
open System.IO.Pipelines
open CoreXml
open CoreXml.Serialization
open Xunit

type Shape =
    | Point
    | Circle of radius: float
    | Rectangle of height: float * length: float

[<XmlUnion(Representation = XmlUnionRepresentation.DiscriminatorAttribute, DiscriminatorAttributeName = "kind", DiscriminatorNamespace = "")>]
type DiscShape =
    | Dot
    | Disk of radius: float
    | Box of width: float * height: float

[<Struct>]
type StructValue =
    | Empty
    | IntVal of value: int
    | PairVal of a: string * b: int

type CustomerId = CustomerId of int

type UnnamedTupleUnion =
    | Pair of int * string
    | Single of bool

type MyResult<'T, 'E> =
    | Ok of value: 'T
    | Err of message: 'E

type Expr =
    | Lit of value: int
    | Add of left: Expr * right: Expr

[<XmlRoot("CustomShape", Namespace = "urn:stx:fsharp")>]
type NamespacedShape =
    | Origin
    | Ring of radius: float

[<XmlUnion(Representation = XmlUnionRepresentation.Unwrapped)>]
type UnsupportedUnwrappedDu =
    | A of x: int
    | B of y: string

[<CLIMutable>]
type DrawingEnvelope =
    { Title: string
      Primary: Shape
      Items: List<Shape> }

type FSharpUnionTests() =

    [<Fact>]
    member _.``Tagged class DU round-trips nullary, single-field, and multi-field cases``() =
        let ptXml = XmlSerializer.Serialize<Shape>(Point)
        Assert.Equal("<Shape><Point /></Shape>", ptXml)
        Assert.Equal(Point, XmlSerializer.Deserialize<Shape>(ptXml))

        let circle = Circle 2.5
        let circleXml = XmlSerializer.Serialize<Shape>(circle)
        Assert.Equal("<Shape><Circle><radius>2.5</radius></Circle></Shape>", circleXml)
        Assert.Equal(circle, XmlSerializer.Deserialize<Shape>(circleXml))

        let rect = Rectangle(3.5, 4.25)
        let rectXml = XmlSerializer.Serialize<Shape>(rect)
        Assert.Equal("<Shape><Rectangle><height>3.5</height><length>4.25</length></Rectangle></Shape>", rectXml)
        Assert.Equal(rect, XmlSerializer.Deserialize<Shape>(rectXml))

    [<Fact>]
    member _.``DiscriminatorAttribute class DU round-trips and rejects unknown discriminator``() =
        let disk = Disk 7.5
        let xml = XmlSerializer.Serialize<DiscShape>(disk)
        Assert.Equal("<DiscShape kind=\"Disk\"><radius>7.5</radius></DiscShape>", xml)
        Assert.Equal(disk, XmlSerializer.Deserialize<DiscShape>(xml))

        let box = Box(2.0, 5.0)
        let boxXml = XmlSerializer.Serialize<DiscShape>(box)
        Assert.Equal("<DiscShape kind=\"Box\"><width>2</width><height>5</height></DiscShape>", boxXml)
        Assert.Equal(box, XmlSerializer.Deserialize<DiscShape>(boxXml))

        let dotXml = XmlSerializer.Serialize<DiscShape>(Dot)
        Assert.Equal("<DiscShape kind=\"Dot\" />", dotXml)
        Assert.Equal(Dot, XmlSerializer.Deserialize<DiscShape>(dotXml))

        Assert.Throws<XmlProcessingException>(fun () ->
            XmlSerializer.Deserialize<DiscShape>("<DiscShape kind=\"Triangle\" />") |> ignore) |> ignore

    [<Fact>]
    member _.``Struct DU round-trips all cases and enforces xsi:nil semantics``() =
        let emptyXml = XmlSerializer.Serialize<StructValue>(Empty)
        Assert.Equal("<StructValue><Empty /></StructValue>", emptyXml)
        Assert.Equal(Empty, XmlSerializer.Deserialize<StructValue>(emptyXml))

        let intVal = IntVal 42
        let intXml = XmlSerializer.Serialize<StructValue>(intVal)
        Assert.Equal("<StructValue><IntVal><value>42</value></IntVal></StructValue>", intXml)
        Assert.Equal(intVal, XmlSerializer.Deserialize<StructValue>(intXml))

        let pair = PairVal("hi", 9)
        let pairXml = XmlSerializer.Serialize<StructValue>(pair)
        Assert.Equal("<StructValue><PairVal><a>hi</a><b>9</b></PairVal></StructValue>", pairXml)
        Assert.Equal(pair, XmlSerializer.Deserialize<StructValue>(pairXml))

        // Non-nullable F# struct DU has no null/no-case state -> xsi:nil throws
        Assert.Throws<XmlProcessingException>(fun () ->
            XmlSerializer.Deserialize<StructValue>("<StructValue xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" />") |> ignore) |> ignore

        // Nullable<StructValue> accepts xsi:nil -> null
        let nullableNil = XmlSerializer.Deserialize<Nullable<StructValue>>("<StructValue xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" />")
        Assert.False(nullableNil.HasValue)

        // Reference-type class DU accepts xsi:nil -> null
        let nilShape = XmlSerializer.Deserialize<Shape>("<Shape xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" />")
        Assert.True(obj.ReferenceEquals(nilShape, null))

    [<Fact>]
    member _.``Single-case, unnamed tuple, generic, namespaced, and recursive DUs round-trip``() =
        // Single-case DU
        let cid = CustomerId 1001
        let cidXml = XmlSerializer.Serialize<CustomerId>(cid)
        Assert.Equal("<CustomerId><CustomerId><Item>1001</Item></CustomerId></CustomerId>", cidXml)
        Assert.Equal(cid, XmlSerializer.Deserialize<CustomerId>(cidXml))

        // Unnamed tuple fields (Item1, Item2)
        let pair = Pair(7, "seven")
        let pairXml = XmlSerializer.Serialize<UnnamedTupleUnion>(pair)
        Assert.Equal("<UnnamedTupleUnion><Pair><Item1>7</Item1><Item2>seven</Item2></Pair></UnnamedTupleUnion>", pairXml)
        Assert.Equal(pair, XmlSerializer.Deserialize<UnnamedTupleUnion>(pairXml))

        // Generic DU
        let okVal: MyResult<int, string> = Ok 99
        let okXml = XmlSerializer.Serialize<MyResult<int, string>>(okVal)
        Assert.Equal(okVal, XmlSerializer.Deserialize<MyResult<int, string>>(okXml))

        let errVal: MyResult<int, string> = Err "bad"
        let errXml = XmlSerializer.Serialize<MyResult<int, string>>(errVal)
        Assert.Equal(errVal, XmlSerializer.Deserialize<MyResult<int, string>>(errXml))

        // Namespaced root
        let ring = Ring 3.0
        let ringXml = XmlSerializer.Serialize<NamespacedShape>(ring)
        Assert.Contains("urn:stx:fsharp", ringXml, StringComparison.Ordinal)
        Assert.Equal(ring, XmlSerializer.Deserialize<NamespacedShape>(ringXml))

        // Recursive DU
        let expr = Add(Lit 1, Add(Lit 2, Lit 3))
        let exprXml = XmlSerializer.Serialize<Expr>(expr)
        Assert.Equal(expr, XmlSerializer.Deserialize<Expr>(exprXml))

    [<Fact>]
    member _.``DU inside container class and async Stream and Pipe round-trip``() = task {
        let env =
            { Title = "Sketch"
              Primary = Circle 4.0
              Items = List<Shape>([ Point; Rectangle(1.0, 2.0) ]) }

        // Sync container
        let xml = XmlSerializer.Serialize(env)
        let back = XmlSerializer.Deserialize<DrawingEnvelope>(xml)
        Assert.Equal("Sketch", back.Title)
        Assert.Equal(Circle 4.0, back.Primary)
        Assert.Equal(2, back.Items.Count)
        Assert.Equal(Point, back.Items.[0])
        Assert.Equal(Rectangle(1.0, 2.0), back.Items.[1])

        // Async Stream
        use ms = new MemoryStream()
        do! XmlSerializer.SerializeAsync(ms, env)
        ms.Position <- 0L
        let! fromStream = XmlSerializer.DeserializeAsync<DrawingEnvelope>(ms)
        Assert.Equal(env.Primary, fromStream.Primary)
        Assert.Equal(env.Items.[1], fromStream.Items.[1])

        // Async PipeWriter / PipeReader
        let pipe = Pipe()
        do! XmlSerializer.SerializeAsync(pipe.Writer, env)
        do! pipe.Writer.CompleteAsync()
        let! fromPipe = XmlSerializer.DeserializeAsync<DrawingEnvelope>(pipe.Reader)
        do! pipe.Reader.CompleteAsync()
        Assert.Equal(env.Primary, fromPipe.Primary)
        Assert.Equal(env.Items.[0], fromPipe.Items.[0])
    }

    [<Fact>]
    member _.``Unsupported Unwrapped F# DU and unknown tagged case reject cleanly``() =
        Assert.Throws<NotSupportedException>(fun () ->
            XmlSerializer.Serialize<UnsupportedUnwrappedDu>(A 1) |> ignore) |> ignore

        Assert.Throws<XmlProcessingException>(fun () ->
            XmlSerializer.Deserialize<Shape>("<Shape><Hexagon /></Shape>") |> ignore) |> ignore

        Assert.Throws<XmlProcessingException>(fun () ->
            XmlSerializer.Deserialize<Shape>("<Shape><Circle xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" /></Shape>") |> ignore) |> ignore

    [<Fact>]
    member _.``Multi-field F# DU rejects duplicate field elements on sync and async paths``() = task {
        let dupTagged = "<Shape><Rectangle><height>1.0</height><height>2.0</height><length>3.0</length></Rectangle></Shape>"
        Assert.Throws<XmlProcessingException>(fun () ->
            XmlSerializer.Deserialize<Shape>(dupTagged) |> ignore) |> ignore

        let dupDisc = "<DiscShape kind=\"Box\"><width>1.0</width><height>2.0</height><width>9.0</width></DiscShape>"
        Assert.Throws<XmlProcessingException>(fun () ->
            XmlSerializer.Deserialize<DiscShape>(dupDisc) |> ignore) |> ignore

        let dupStruct = "<StructValue><PairVal><a>first</a><b>1</b><a>second</a></PairVal></StructValue>"
        Assert.Throws<XmlProcessingException>(fun () ->
            XmlSerializer.Deserialize<StructValue>(dupStruct) |> ignore) |> ignore

        use ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(dupTagged))
        let! _ = Assert.ThrowsAsync<XmlProcessingException>(fun () -> XmlSerializer.DeserializeAsync<Shape>(ms).AsTask())
        ()
    }

    [<Fact>]
    member _.``F# DU reference preservation allows valid cases and generic DUs``() =
        let opts = XmlSerializerOptions(ReferenceHandler = XmlReferenceHandler.Preserve)
        let shared = Circle 5.0
        let env =
            { Title = "Shared"
              Primary = shared
              Items = List<Shape>([ shared; Point ]) }
        let xml = XmlSerializer.Serialize(env, opts)
        let back = XmlSerializer.Deserialize<DrawingEnvelope>(xml, opts)
        Assert.Same(back.Primary, back.Items.[0])
        Assert.Equal(Circle 5.0, back.Primary)

        let genericShared: MyResult<int, string> = Ok 42
        let genericList = List<MyResult<int, string>>([ genericShared; genericShared ])
        let gXml = XmlSerializer.Serialize(genericList, opts)
        let gBack = XmlSerializer.Deserialize<List<MyResult<int, string>>>(gXml, opts)
        Assert.Same(gBack.[0], gBack.[1])
        Assert.Equal(Ok 42, gBack.[0])
