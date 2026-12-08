// ---------------------------------------------------------------------------
// REST-to-MCP governed gateway: reference deployment.
// Assumes the platform team already runs an APIM instance (Developer, Basic,
// Standard, Premium, or a v2 tier; not workspaces) with a system-assigned
// managed identity. Deploy into the APIM's resource group:
//
//   az deployment group create -g <rg> -f infra/main.bicep -p infra/main.parameters.json
// ---------------------------------------------------------------------------
targetScope = 'resourceGroup'

@description('Existing APIM instance name.')
param apimName string

@description('Base URL of the backend REST API (App Service / Container Apps / AKS ingress).')
param backendUrl string

@description('Entra tenant id.')
param tenantId string = subscription().tenantId

@description('App ID URI of the MCP gateway app registration (audience clients request tokens for).')
param mcpAudience string

@description('App ID URI of the backend API app registration (APIM managed identity requests tokens for it).')
param backendAppIdUri string

@description('Calls per minute, per user.')
param rateLimitCallsPerMinute int = 60

@description('Calls per day, per user.')
param dailyQuota int = 5000

var backingApiId = 'reinsurance-read-api'

resource apim 'Microsoft.ApiManagement/service@2024-05-01' existing = {
  name: apimName
}

// ---- Named values referenced by the policy XML as {{name}} -----------------
var namedValues = {
  'mcp-tenant-id': tenantId
  'mcp-audience': mcpAudience
  'backend-app-id-uri': backendAppIdUri
  'mcp-rate-limit-calls': string(rateLimitCallsPerMinute)
  'mcp-daily-quota': string(dailyQuota)
}

resource nv 'Microsoft.ApiManagement/service/namedValues@2024-05-01' = [for item in items(namedValues): {
  parent: apim
  name: item.key
  properties: {
    displayName: item.key
    value: item.value
    secret: false
  }
}]

// ---- 1. Import the backing REST API from the contract ----------------------
resource backingApi 'Microsoft.ApiManagement/service/apis@2024-05-01' = {
  parent: apim
  name: backingApiId
  properties: {
    displayName: 'Reinsurance Read API'
    path: 'reinsurance/v1'
    protocols: [ 'https' ]
    serviceUrl: backendUrl
    format: 'openapi'
    value: loadTextContent('../contracts/reinsurance-api.openapi.yaml')
    subscriptionRequired: true      // direct REST consumers still need a key; MCP path uses Entra
    apiType: 'http'
  }
}

resource backingApiPolicy 'Microsoft.ApiManagement/service/apis/policies@2024-05-01' = {
  parent: backingApi
  name: 'policy'
  properties: {
    format: 'rawxml'
    value: loadTextContent('policies/backend-api-policy.xml')
  }
  dependsOn: [ nv ]
}

// ---- 2. Expose selected operations as an MCP server ------------------------
module reinsuranceMcp 'modules/mcp-from-rest.bicep' = {
  name: 'mcp-reinsurance'
  params: {
    apimName: apimName
    backingApiId: backingApi.name
    mcpServerId: 'reinsurance-mcp'
    displayName: 'Reinsurance MCP (read-only)'
    mcpDescription: 'Read-only tools for reinsurance treaties and ceded claims.'
    policyXml: loadTextContent('policies/mcp-server-policy.xml')
    tools: [
      {
        name: 'get-treaty'
        operation: 'get-treaty'
        description: 'Get full details of one reinsurance treaty when you know its id (TRT-YYYY-NNNN).'
      }
      {
        name: 'search-treaties'
        operation: 'search-treaties'
        description: 'Find treaties by cedent, line of business, inception year or status. Returns summaries; max 50.'
      }
      {
        name: 'search-claims'
        operation: 'search-claims'
        description: 'Search claims ceded under treaties. Needs at least one filter. Amounts are per-claim currency.'
      }
    ]
  }
  dependsOn: [ nv, backingApiPolicy ]
}

output mcpEndpoint string = reinsuranceMcp.outputs.mcpEndpoint
output apimPrincipalId string = apim.identity.principalId
