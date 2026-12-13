namespace Probe
type Shape = Point | Circle of radius:int
[<Struct>]
type Pair = Empty | Two of left:int * right:int
type Expr = Val of n:int | Add of left:Expr * right:Expr
[<CLIMutable>]
type Drawing = { Primary:Shape; Id:int }
