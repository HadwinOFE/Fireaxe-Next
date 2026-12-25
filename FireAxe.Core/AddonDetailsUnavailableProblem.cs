using System;
using System.Net;

namespace FireAxe;

public class AddonDetailsUnavailableProblem : AddonProblem
{
    public AddonDetailsUnavailableProblem(AddonNode addon) : base(addon)
    {

    }

    public WorkshopMetadataFailureKind? FailureKind { get; init; }

    public NetworkError? FailureReason { get; init; }

    public HttpStatusCode? FailureStatus { get; init; }

    public WorkshopFailureStage? FailureStage { get; init; }
}
