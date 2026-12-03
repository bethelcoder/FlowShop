using Flowshop.Modules.Identity.Domain;

namespace Flowshop.Modules.Identity.Contracts;

public sealed record MembershipDto(Guid StoreId, StoreRole Role);

public sealed record MeDto(Guid Id, string Email, bool EmailConfirmed, bool TwoFactorEnabled, IReadOnlyList<MembershipDto> Memberships);

public sealed record MemberDto(Guid UserId, string Email, StoreRole Role, DateTimeOffset JoinedAt);

public sealed record PendingInvitationDto(Guid Id, string Email, StoreRole Role, DateTimeOffset ExpiresAt);

public sealed record InviteRequest(string Email, StoreRole Role);

public sealed record InvitationCreated(Guid Id, string Email, StoreRole Role, string InviteUrl, DateTimeOffset ExpiresAt);

public sealed record AcceptInvitationRequest(string Token);

public sealed record AcceptedInvitation(Guid StoreId, StoreRole Role);
