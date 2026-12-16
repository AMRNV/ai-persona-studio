using './main.bicep'

// Fill in locally; don't commit real values. `az ad signed-in-user show --query id -o tsv` gives the object ID.
param operatorObjectId = '00000000-0000-0000-0000-000000000000'
param operatorLogin = 'operator'
param location = 'canadacentral'
