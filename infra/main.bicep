extension microsoftGraphV1

@description('Azure region for all resources.')
param location string = 'eastus'

@description('Environment name used for resource naming (set by azd).')
param environmentName string

// ─── Microsoft Entra sign-in ────────────────────────────────────────────────
//
// MCP clients sign in to Entra directly, and the server validates the tokens Entra issues. The server
// holds no client secret and issues no tokens of its own, so there is nothing secret to provision.
//
// By default this template creates both app registrations: one for the DevBrain server and one public
// client that MCP clients sign in through. Set entraClientId to use registrations you manage yourself.

@description('Optional client ID of a DevBrain server app registration you manage yourself. Leave empty to have this template create the server and MCP client registrations.')
param entraClientId string = ''

@description('Optional Entra tenant GUID, used only together with entraClientId when users sign in from a tenant other than this subscription\'s. Ignored when the template creates the registrations, because it can only create them in the subscription\'s tenant.')
param entraTenantId string = ''

@description('Optional comma-separated redirect URIs to add to the MCP client registration this template creates, for example the callback URL ChatGPT shows for its app.')
param mcpClientRedirectUris string = ''

@description('Public host name clients connect to, for example devbrain.contoso.com. The Entra Application ID URI must be https://<this host>/mcp, and Entra only accepts a host on a domain verified in the tenant, so the default Container Apps host name can\'t be used.')
@minLength(1)
param customDomainName string

@description('Optional resource ID of the Container Apps certificate for customDomainName. Set it after you bind the host name to the Container App, so later provisions keep the binding. Not used with Front Door, which serves the host name itself.')
param customDomainCertificateId string = ''

// The placeholder listens on 8080 and serves /healthz, so the first revision passes the same ingress
// port and probes as DevBrain itself before azd deploys the real image.
@description('Container image used when provisioning the Container App. azd replaces it with the built DevBrain image during deployment.')
param containerAppImage string = 'mcr.microsoft.com/dotnet/samples:aspnetapp'

@description('Minimum Container App replica count. Set to 1 or higher when interactive cold-start latency is important.')
@minValue(0)
param containerAppMinReplicas int = 0

@description('Maximum Container App replica count.')
@minValue(1)
param containerAppMaxReplicas int = 3

@description('Create the Cosmos DB account in serverless (pay-per-request) mode instead of provisioned throughput. Useful when the subscription\'s one free-tier account is already taken. Applies only when the account is first created; Cosmos DB cannot switch an existing account to serverless.')
param cosmosServerless bool = false

// ─── Optional Azure Front Door ──────────────────────────────────────────────

@description('Optional existing Azure Front Door Standard/Premium profile to publish DevBrain through. The app then rejects requests that did not come through this profile.')
param frontDoorProfileName string = ''

@description('Resource group of the Front Door profile. Defaults to this deployment\'s resource group.')
param frontDoorResourceGroupName string = ''

@description('Subscription ID of the Front Door profile. Defaults to this deployment\'s subscription.')
param frontDoorSubscriptionId string = ''

@description('SKU of the existing Front Door profile; the DevBrain WAF policy is created with the matching SKU.')
@allowed([
  'Standard_AzureFrontDoor'
  'Premium_AzureFrontDoor'
])
param frontDoorSkuName string = 'Standard_AzureFrontDoor'

@description('Optional Azure DNS zone that hosts customDomainName. When set with Front Door, the CNAME and domain-validation TXT records are created there.')
param dnsZoneName string = ''

@description('Resource group of the Azure DNS zone. Defaults to the Front Door resource group.')
param dnsZoneResourceGroupName string = ''

@description('Subscription ID of the Azure DNS zone. Defaults to the Front Door subscription.')
param dnsZoneSubscriptionId string = ''

@description('Optional comma-separated two-letter country codes the Front Door WAF allows, for example "US,CA". Empty allows every country.')
param frontDoorAllowedCountryCodes string = ''

var resourceToken = toLower(uniqueString(subscription().id, environmentName, location))

// ─── Cosmos DB ───────────────────────────────────────────────────────────────

resource cosmosAccount 'Microsoft.DocumentDB/databaseAccounts@2024-05-15' = {
  name: 'cosmos-devbrain-${resourceToken}'
  location: location
  kind: 'GlobalDocumentDB'
  properties: {
    databaseAccountOfferType: 'Standard'
    enableFreeTier: false
    capabilities: cosmosServerless ? [{ name: 'EnableServerless' }] : []
    enableAutomaticFailover: true
    minimalTlsVersion: 'Tls12'
    defaultIdentity: 'FirstPartyIdentity'
    analyticalStorageConfiguration: {
      schemaType: 'WellDefined'
    }
    consistencyPolicy: {
      defaultConsistencyLevel: 'Session'
    }
    locations: [
      {
        locationName: location
        failoverPriority: 0
        isZoneRedundant: false
      }
    ]
  }
}

resource cosmosDatabase 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases@2024-05-15' = {
  parent: cosmosAccount
  name: 'devbrain'
  properties: {
    resource: {
      id: 'devbrain'
    }
  }
}

resource cosmosContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2024-05-15' = {
  parent: cosmosDatabase
  name: 'documents'
  properties: {
    resource: {
      id: 'documents'
      partitionKey: {
        paths: ['/key']
        kind: 'Hash'
      }
      // Enable per-item TTL (defaultTtl: -1 means "TTL feature on, but no default
      // expiration"). Real documents have no `ttl` field so they live forever;
      // chunked-upload staging docs (UpsertDocumentChunked) set `ttl` explicitly
      // so abandoned uploads self-clean after a few hours.
      defaultTtl: -1
    }
  }
}

// ─── Log Analytics + Application Insights ───────────────────────────────────

resource logAnalyticsWorkspace 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: 'log-devbrain-${resourceToken}'
  location: location
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
  }
}

resource applicationInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: 'appi-devbrain-${resourceToken}'
  location: location
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: logAnalyticsWorkspace.id
  }
}

// ─── Container Apps hosting ─────────────────────────────────────────────────

resource containerRegistry 'Microsoft.ContainerRegistry/registries@2023-07-01' = {
  name: 'acrdevbrain${substring(resourceToken, 0, 6)}'
  location: location
  sku: {
    name: 'Basic'
  }
  properties: {
    adminUserEnabled: false
    publicNetworkAccess: 'Enabled'
    policies: {
      quarantinePolicy: {
        status: 'disabled'
      }
      retentionPolicy: {
        days: 7
        status: 'disabled'
      }
      trustPolicy: {
        type: 'Notary'
        status: 'disabled'
      }
    }
  }
}

resource containerAppsEnvironment 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: 'cae-devbrain-${substring(resourceToken, 0, 6)}'
  location: location
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logAnalyticsWorkspace.properties.customerId
        sharedKey: logAnalyticsWorkspace.listKeys().primarySharedKey
      }
    }
  }
}

resource containerAppIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-devbrain-${substring(resourceToken, 0, 6)}'
  location: location
}

// ─── Entra app registrations ────────────────────────────────────────────────

var manageEntraApps = empty(entraClientId)
// Registrations this template creates always live in the subscription's tenant, so that is the
// tenant the server must trust. A different tenant only applies to registrations managed elsewhere.
var effectiveTenantId = manageEntraApps || empty(entraTenantId) ? tenant().tenantId : entraTenantId
var entraScopeName = 'documents.readwrite'
var entraScopeId = guid(resourceGroup().id, environmentName, 'scope', entraScopeName)
var entraUserRoleId = guid(resourceGroup().id, environmentName, 'role', 'DevBrain.User')

// Entra ignores the port on http://localhost redirect URIs, so clients that listen on a random port match.
var defaultMcpClientRedirectUris = [
  'http://localhost/callback' // OpenCode, scripts/get-access-token.ps1, and other clients that listen on /callback
  'http://localhost' // Clients that sign in through a system browser on a bare loopback address
  'http://127.0.0.1:33418/' // VS Code
  'https://claude.ai/api/mcp/auth_callback' // Claude (claude.ai, desktop, mobile)
]
var extraMcpClientRedirectUris = empty(mcpClientRedirectUris) ? [] : filter(map(split(mcpClientRedirectUris, ','), uri => trim(uri)), uri => !empty(uri))

// A public client with no secret. Every MCP client signs in through it, each with its own redirect URI.
resource mcpClientApp 'Microsoft.Graph/applications@v1.0' = if (manageEntraApps) {
  uniqueName: 'devbrain-mcp-client-${resourceToken}'
  displayName: 'DevBrain MCP Client (${environmentName})'
  signInAudience: 'AzureADMyOrg'
  publicClient: {
    redirectUris: union(defaultMcpClientRedirectUris, extraMcpClientRedirectUris)
  }
}

resource mcpClientServicePrincipal 'Microsoft.Graph/servicePrincipals@v1.0' = if (manageEntraApps) {
  appId: mcpClientApp!.appId
}

// The DevBrain server as an API. It stays a pure resource: no redirect URIs and no credentials, so
// Entra never issues an ID token for it.
resource serverApp 'Microsoft.Graph/applications@v1.0' = if (manageEntraApps) {
  uniqueName: 'devbrain-server-${resourceToken}'
  displayName: 'DevBrain (${environmentName})'
  signInAudience: 'AzureADMyOrg'
  // Clients name the resource by its URL, and Entra issues a token only when that URL is the
  // Application ID URI. Entra accepts it only on a domain verified in the tenant.
  identifierUris: [
    'https://${toLower(customDomainName)}/mcp'
  ]
  api: {
    requestedAccessTokenVersion: 2
    oauth2PermissionScopes: [
      {
        id: entraScopeId
        value: entraScopeName
        // Admin consent only: the MCP client is pre-authorized, and no other client application
        // should be able to obtain this scope through user consent.
        type: 'Admin'
        isEnabled: true
        adminConsentDisplayName: 'Read and write DevBrain documents'
        adminConsentDescription: 'Read and write DevBrain documents as the signed-in user.'
        userConsentDisplayName: 'Read and write DevBrain documents'
        userConsentDescription: 'Read and write DevBrain documents on your behalf.'
      }
    ]
    // Pre-authorizing the client means users aren't asked to consent.
    preAuthorizedApplications: [
      {
        appId: mcpClientApp!.appId
        delegatedPermissionIds: [
          entraScopeId
        ]
      }
    ]
  }
  appRoles: [
    {
      id: entraUserRoleId
      value: 'DevBrain.User'
      displayName: 'DevBrain User'
      description: 'Can connect to DevBrain'
      allowedMemberTypes: [
        'User'
      ]
      isEnabled: true
    }
  ]
}

// The enterprise application where users and groups are assigned the DevBrain User role. Requiring
// assignment makes Entra stop unassigned users at sign-in.
resource serverServicePrincipal 'Microsoft.Graph/servicePrincipals@v1.0' = if (manageEntraApps) {
  appId: serverApp!.appId
  appRoleAssignmentRequired: true
}

var effectiveEntraClientId = manageEntraApps ? serverApp!.appId : entraClientId

var containerAppName = 'ca-devbrain-${substring(resourceToken, 0, 6)}'
var containerAppHostName = '${containerAppName}.${containerAppsEnvironment.properties.defaultDomain}'
var containerAppBaseUrl = 'https://${containerAppHostName}'

// Front Door forwards with the Container Apps host name as the Host header, so AllowedHosts keeps it
// alongside the public name.
var publicBaseUrl = 'https://${normalizedCustomDomainName}'
var allowedHosts = '${normalizedCustomDomainName};${containerAppHostName}'

// The Front Door profile and DNS zone may live in other subscriptions of the same tenant, for example a
// shared edge subscription and a shared DNS subscription.
var useFrontDoor = !empty(frontDoorProfileName)

// A deployment replaces the app's ingress settings, so a host name bound outside the template is removed
// by the next provision unless it's declared here.
var containerAppCustomDomains = !useFrontDoor && !empty(customDomainCertificateId) ? [
  {
    name: normalizedCustomDomainName
    certificateId: customDomainCertificateId
    bindingType: 'SniEnabled'
  }
] : []
var frontDoorSubscription = empty(frontDoorSubscriptionId) ? subscription().subscriptionId : frontDoorSubscriptionId
var frontDoorResourceGroup = empty(frontDoorResourceGroupName) ? resourceGroup().name : frontDoorResourceGroupName
var useFrontDoorDns = useFrontDoor && !empty(dnsZoneName)
var dnsZoneSubscription = empty(dnsZoneSubscriptionId) ? frontDoorSubscription : dnsZoneSubscriptionId
var dnsZoneResourceGroup = empty(dnsZoneResourceGroupName) ? frontDoorResourceGroup : dnsZoneResourceGroupName
var normalizedDnsZoneName = toLower(dnsZoneName)
var normalizedCustomDomainName = toLower(customDomainName)

module frontDoor 'modules/front-door.bicep' = if (useFrontDoor) {
  name: 'devbrain-front-door-${substring(resourceToken, 0, 6)}'
  scope: resourceGroup(frontDoorSubscription, frontDoorResourceGroup)
  params: {
    profileName: frontDoorProfileName
    skuName: frontDoorSkuName
    resourceToken: substring(resourceToken, 0, 6)
    customDomainName: normalizedCustomDomainName
    originHostName: containerAppHostName
    dnsZoneId: useFrontDoorDns ? resourceId(dnsZoneSubscription, dnsZoneResourceGroup, 'Microsoft.Network/dnsZones', normalizedDnsZoneName) : ''
    allowedCountryCodes: empty(frontDoorAllowedCountryCodes) ? [] : map(split(frontDoorAllowedCountryCodes, ','), code => toUpper(trim(code)))
  }
}

module frontDoorDns 'modules/front-door-dns.bicep' = if (useFrontDoorDns) {
  name: 'devbrain-front-door-dns-${substring(resourceToken, 0, 6)}'
  scope: resourceGroup(dnsZoneSubscription, dnsZoneResourceGroup)
  params: {
    dnsZoneName: normalizedDnsZoneName
    // The custom domain must sit below the zone apex, for example devbrain.contoso.com in contoso.com.
    recordName: useFrontDoorDns ? substring(normalizedCustomDomainName, 0, length(normalizedCustomDomainName) - length(normalizedDnsZoneName) - 1) : ''
    endpointHostName: useFrontDoor ? frontDoor!.outputs.endpointHostName : ''
    validationToken: useFrontDoor ? frontDoor!.outputs.customDomainValidationToken : ''
  }
}

resource containerApp 'Microsoft.App/containerApps@2024-03-01' = {
  name: containerAppName
  location: location
  tags: {
    'azd-service-name': 'server'
  }
  identity: {
    type: 'SystemAssigned, UserAssigned'
    userAssignedIdentities: {
      '${containerAppIdentity.id}': {}
    }
  }
  properties: {
    managedEnvironmentId: containerAppsEnvironment.id
    configuration: {
      activeRevisionsMode: 'Single'
      // The public placeholder image keeps initial provisioning independent of ACR. The registry uses
      // the user-assigned identity because its AcrPull grant can exist before the app is created; a
      // system-assigned identity only exists once the app does, which stalls the first provision.
      registries: [
        {
          server: containerRegistry.properties.loginServer
          identity: containerAppIdentity.id
        }
      ]
      ingress: {
        external: true
        allowInsecure: false
        targetPort: 8080
        transport: 'auto'
        customDomains: containerAppCustomDomains
      }
    }
    template: {
      containers: [
        {
          name: 'server'
          image: containerAppImage
          resources: {
            cpu: json('0.5')
            memory: '1Gi'
          }
          env: [
            { name: 'ASPNETCORE_HTTP_PORTS', value: '8080' }
            { name: 'AZURE_CLIENT_ID', value: containerAppIdentity.properties.clientId }
            { name: 'AllowedHosts', value: allowedHosts }
            { name: 'CosmosDb__AccountEndpoint', value: cosmosAccount.properties.documentEndpoint }
            { name: 'CosmosDb__DatabaseName', value: 'devbrain' }
            { name: 'CosmosDb__ContainerName', value: 'documents' }
            { name: 'APPLICATIONINSIGHTS_CONNECTION_STRING', value: applicationInsights.properties.ConnectionString }
            { name: 'OAuth__BaseUrl', value: publicBaseUrl }
            { name: 'FrontDoor__Id', value: useFrontDoor ? frontDoor!.outputs.frontDoorId : '' }
            { name: 'OAuth__EntraTenantId', value: effectiveTenantId }
            { name: 'OAuth__EntraClientId', value: effectiveEntraClientId }
            { name: 'RateLimit__PermitLimit', value: '120' }
            { name: 'RateLimit__WindowSeconds', value: '60' }
            { name: 'Server__MaxRequestBodySizeBytes', value: '4194304' }
          ]
          probes: [
            {
              type: 'Startup'
              httpGet: {
                path: '/healthz'
                port: 8080
                scheme: 'HTTP'
                httpHeaders: [
                  { name: 'Host', value: containerAppHostName }
                ]
              }
              initialDelaySeconds: 1
              periodSeconds: 5
              timeoutSeconds: 3
              failureThreshold: 30
            }
            {
              type: 'Readiness'
              httpGet: {
                path: '/healthz'
                port: 8080
                scheme: 'HTTP'
                httpHeaders: [
                  { name: 'Host', value: containerAppHostName }
                ]
              }
              periodSeconds: 5
              timeoutSeconds: 3
              failureThreshold: 3
              successThreshold: 1
            }
            {
              type: 'Liveness'
              httpGet: {
                path: '/healthz'
                port: 8080
                scheme: 'HTTP'
                httpHeaders: [
                  { name: 'Host', value: containerAppHostName }
                ]
              }
              initialDelaySeconds: 15
              periodSeconds: 10
              timeoutSeconds: 3
              failureThreshold: 3
            }
          ]
        }
      ]
      scale: {
        minReplicas: containerAppMinReplicas
        maxReplicas: containerAppMaxReplicas
      }
    }
  }
  dependsOn: [
    containerAppIdentityAcrPullRole
  ]
}

// ─── Cosmos DB RBAC (Managed Identity) ───────────────────────────────────────

// Cosmos DB Built-in Data Contributor role
var cosmosDataContributorRoleId = '00000000-0000-0000-0000-000000000002'
var containerAppCosmosRoleAssignmentName = guid(cosmosAccount.id, containerAppIdentity.id, cosmosDataContributorRoleId)

// ─── Container App managed-identity access ──────────────────────────────────

resource containerAppAcrPullRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(containerRegistry.id, containerApp.id, '7f951dda-4ed3-4680-a7ca-43fe172d538d')
  scope: containerRegistry
  properties: {
    principalId: containerApp.identity.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '7f951dda-4ed3-4680-a7ca-43fe172d538d')
  }
}

resource containerAppIdentityAcrPullRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(containerRegistry.id, containerAppIdentity.id, '7f951dda-4ed3-4680-a7ca-43fe172d538d')
  scope: containerRegistry
  properties: {
    principalId: containerAppIdentity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '7f951dda-4ed3-4680-a7ca-43fe172d538d')
  }
}

// Cosmos native SQL role assignments do not accept principalType. A newly-created managed
// identity can therefore be rejected while it is still replicating through Entra. The azd
// postprovision hook creates this deterministic assignment with a bounded, idempotent retry.

// ─── Outputs ─────────────────────────────────────────────────────────────────

output AZURE_CONTAINER_APP_URL string = containerAppBaseUrl
output DEVBRAIN_PUBLIC_URL string = publicBaseUrl
output DEVBRAIN_MCP_URL string = '${publicBaseUrl}/mcp'
output ENTRA_APPLICATION_ID_URI string = '${publicBaseUrl}/mcp'
output ENTRA_SCOPE string = '${publicBaseUrl}/mcp/${entraScopeName}'
output ENTRA_TENANT_ID string = effectiveTenantId
output ENTRA_SERVER_CLIENT_ID string = effectiveEntraClientId
output ENTRA_MCP_CLIENT_ID string = manageEntraApps ? mcpClientApp!.appId : ''
output FRONT_DOOR_ENDPOINT_HOST_NAME string = useFrontDoor ? frontDoor!.outputs.endpointHostName : ''
output FRONT_DOOR_DOMAIN_VALIDATION_TOKEN string = useFrontDoor ? frontDoor!.outputs.customDomainValidationToken : ''
output AZURE_CONTAINER_REGISTRY_NAME string = containerRegistry.name
output AZURE_CONTAINER_REGISTRY_ENDPOINT string = containerRegistry.properties.loginServer
output AZURE_CONTAINER_APP_IDENTITY_PRINCIPAL_ID string = containerAppIdentity.properties.principalId
output AZURE_CONTAINER_APP_COSMOS_ROLE_ASSIGNMENT_ID string = containerAppCosmosRoleAssignmentName
output AZURE_COSMOS_ACCOUNT_ID string = cosmosAccount.id
output AZURE_COSMOS_ACCOUNT_NAME string = cosmosAccount.name
output AZURE_LOG_ANALYTICS_WORKSPACE_ID string = logAnalyticsWorkspace.id
output AZURE_RESOURCE_GROUP string = resourceGroup().name
output COSMOS_ACCOUNT_ENDPOINT string = cosmosAccount.properties.documentEndpoint
