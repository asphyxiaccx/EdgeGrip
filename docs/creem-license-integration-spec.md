# Optional Creem distribution

The itch.io Pro executable remains an offline purchase. Compile it with EDGEGRIP_PRO. A future standalone store build uses a separate EDGEGRIP_CREEM symbol and an entitlement service. Reject simultaneous store symbols in MSBuild. The Lite build has no activation UI. No purchase key or merchant credential belongs in a client build.

## Contract

```csharp
public interface ICreemLicenseService
{
    Task<Entitlement> ActivateAsync(string key, CancellationToken cancellation);
    Task<Entitlement> RefreshAsync(CancellationToken cancellation);
    Task DeactivateAsync(CancellationToken cancellation);
    Entitlement ReadCached();
}
```

Entitlement contains a state (Unlicensed, Active, OfflineGrace, Expired, Revoked or SeatsFull), last verified UTC time, next refresh and offline deadline. UI observes the effective state. Settings JSON never grants edition access.

## First activation

The desktop client generates a random installation identifier. The merchant backend authenticates its own Creem requests and validates the expected product and live/test environment. Activate an instance with POST /v1/licenses/activate, then validate key and instance ID with POST /v1/licenses/validate. A validation alone does not allocate a seat. Configure five activations per license. Use a random alias rather than a computer name, serial number or hardware fingerprint. Deactivation frees the selected instance using POST /v1/licenses/deactivate.

Serialize activation per purchase and installation on the backend. Persist the returned instance before signing a lease. On an ambiguous upstream timeout reconcile the existing allocation before retrying. Do not consume a seat on each startup.

## Local state

The backend signs a versioned lease containing product, instance, issue time, expiry and key ID. Keep the signing key server-side and verify using a pinned public key. Store the lease atomically at %LOCALAPPDATA%\EdgeGrip\license.dat. Protect the refresh credential with current-user DPAPI. Never include credentials, tokens or installation IDs in copied diagnostics.

Refresh in the background with cancellation and a five-second request deadline. Proposed offline policy is seven days from the last successful verification, capped at license expiry. A timeout preserves an unexpired signed lease and shows the next retry time. An expired lease leaves Lite available. An explicit revocation clears the entitlement; an invalid signature cannot enter grace. Handle clock rollback and key rotation in the store build's tests before release.

Contract reference: https://docs.creem.io/skills/creem-api/REFERENCE
