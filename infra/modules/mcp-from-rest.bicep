// ---------------------------------------------------------------------------
// Reusable unit: expose selected operations of an APIM-managed REST API
// as a governed MCP server. Onboarding a new API = one more call to this module.
// ---------------------------------------------------------------------------
@description('Existing API Management instance name.')
param apimName string

@description('API id of the backing REST API already in APIM.')
param backingApiId string

@description('Resource name / id of the MCP server. Also used as its URL path.')
@minLength(3)
param mcpServerId string

param displayName string
param mcpDescription string

@description('Operations to expose. Each item: { name: tool name, operation: APIM operation name, description: tool description for the LLM }')
param tools array

@description('Policy XML applied at MCP server scope.')
param policyXml string

resource apim 'Microsoft.ApiManagement/service@2025-09-01-preview' existing = {
  name: apimName
}

resource mcpServer 'Microsoft.ApiManagement/service/apis@2025-09-01-preview' = {
  parent: apim
  name: mcpServerId
  properties: {
    type: 'mcp'
    displayName: displayName
    description: mcpDescription
    path: mcpServerId
    protocols: [ 'https' ]
    // Auth is Entra JWT in the policy; MCP clients don't send APIM subscription keys well.
    subscriptionRequired: false
  }
}

resource mcpTools 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = [for t in tools: {
  parent: mcpServer
  name: t.name
  properties: {
    displayName: t.name
    description: t.description
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', apimName, backingApiId, t.operation)
  }
}]

resource mcpPolicy 'Microsoft.ApiManagement/service/apis/policies@2025-09-01-preview' = {
  parent: mcpServer
  name: 'policy'
  properties: {
    format: 'rawxml'
    value: policyXml
  }
}

output mcpServerName string = mcpServer.name
output mcpEndpoint string = '${apim.properties.gatewayUrl}/${mcpServerId}/mcp'
