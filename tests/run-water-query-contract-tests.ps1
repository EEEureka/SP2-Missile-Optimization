param([Parameter(Mandatory)][string]$GameDir)

$ErrorActionPreference = 'Stop'
Add-Type -LiteralPath (Join-Path $GameDir 'BepInEx/core/Mono.Cecil.dll')
$managed = Join-Path $GameDir 'SimplePlanes 2_Data/Managed'

# Read managed IL without invoking Unity, creating a renderer or posting a GPU query.
function Read-MethodBody($Type, [string]$Name) {
    $methods = @($Type.Methods | Where-Object Name -eq $Name)
    if ($methods.Count -ne 1 -or -not $methods[0].HasBody) {
        throw "Expected one managed method $($Type.FullName).$Name"
    }
    $tokens = foreach ($instruction in $methods[0].Body.Instructions) {
        $operand = $instruction.Operand
        if ($operand -is [Mono.Cecil.Cil.Instruction]) { $operand = '@' }
        elseif ($operand -is [Mono.Cecil.MemberReference]) { $operand = $operand.Name }
        if ($null -eq $operand) { $instruction.OpCode.Name }
        else { "$($instruction.OpCode.Name) $operand" }
    }
    $tokens -join '; '
}

function Assert-Contract([string]$Body, [string]$Pattern, [string]$Meaning) {
    if ($Body -cnotlike $Pattern) { throw "Changed water query contract: $Meaning" }
    Write-Host "PASS $Meaning"
}

$game = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $managed 'Game.dll'))
try {
    $manager = $game.MainModule.GetType('Assets.Scripts.Environment.Water.WaterQueryManager')
    $frame = $manager.NestedTypes | Where-Object Name -eq 'WaterHeightQueryFrame'
    $entry = Read-MethodBody $manager 'QueryHeightDisplacement'
    Assert-Contract $entry '*ldfld _queryApi; brtrue*; ldarg.2; ldc.r4 0; callvirt Invoke*' 'A missing provider invokes the public callback with zero'
    Assert-Contract $entry '*ldfld _pendingQuery; dup; brtrue*; pop; leave*; ldarg.1; ldarg.2; call QueryHeightDisplacement*' 'An absent pending frame leaves the request without a callback'

    $prepare = Read-MethodBody $frame 'PrepareQueryForSubmit'
    Assert-Contract $prepare '*get_GridSize; call GetGridPositions*ldfld _queryPointIndexMap*TryGetValue*ldfld _queryPoints*stelem.any Vector3*ldfld _queries*ldfld _requestedQueryCallbacks*callvirt Add*' 'A frame shares sample slots by grid key and maps callbacks to those slots'
    Assert-Contract $prepare '*get_MaxQueries; blt*set_QueryCountExceeded*ldfld _invalidQueries*ldfld _requestedQueryCallbacks*callvirt Add*' 'Requests exceeding the native grid budget enter a separate callback list'
    $apply = Read-MethodBody $frame 'ApplyQueryResults'
    Assert-Contract $apply '*get_SeaLevel*ldfld _queryResults*ldfld Item1; ldelem.r4; ldloc*; sub; *ldfld Item2*callvirt Invoke*' 'The accepted value is the height at the matched slot minus sea level'
    Assert-Contract $apply '*ldfld _invalidQueries; callvirt GetEnumerator*get_Current; ldc.r4 0; callvirt Invoke*' 'Over-budget requests deliver the same zero value as a valid level surface'

    $post = Read-MethodBody $frame 'SubmitQuery'
    Assert-Contract $post '*ldfld _queryPoints; ldc.i4.0; ldarg.0; call get_QueryCount; call AsSpan*call get_QueryId*callvirt QueryOnce*call get_frameCount*stfld _querySubmitFrame*' 'Submission uses this batch ID, the populated coordinate slots and a frame timestamp'
    $result = Read-MethodBody $frame 'GetQueryResults'
    Assert-Contract $result '*call get_QueryId*ldfld _queryResults*callvirt GetQueryResults*callvirt RetrieveSucceeded; brfalse*; ldarg.0; call ApplyQueryResults*' 'The batch is read by ID and applied only after Crest reports success'
    Assert-Contract $result '*get_frameCount*ldflda _querySubmitFrame; call get_Value; ldc.i4.6; add; blt*call LogError; ldc.i4.1*' 'A result may be abandoned six frames after submission'
    $update = Read-MethodBody $manager 'Update'
    Assert-Contract $update '*call GetQueryApi*ldfld _queryApi; beq*stfld _queryApi*ldfld _activeQueries; callvirt Dequeue*callvirt Reset*' 'Changing providers abandons active batches'
    Assert-Contract $update '*callvirt UpdateQuery*ldfld _activeQueriesSwap; callvirt Dequeue*callvirt Reset*' 'Completing a newer batch can retire earlier pending batches'
} finally {
    $game.Dispose()
}

$crest = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $managed 'WaveHarmonic.Crest.dll'))
try {
    $provider = $crest.MainModule.GetType('WaveHarmonic.Crest.CollisionQueryJundroo')
    $submit = Read-MethodBody $provider 'QueryOnce'
    Assert-Contract $submit '*UpdateQueryPoints; brtrue*; ldloc*; ldc.i4.2; or*' 'Failure to submit a one-shot batch sets status flag 0x2'
    $read = Read-MethodBody $provider 'GetQueryResults'
    Assert-Contract $read '*ldarg.1; ldnull; ldarg.2; ldarg.3; callvirt JRetrieveResults; brtrue*; ldloc*; ldc.i4.1; or*' 'Missing results for this owner set status flag 0x1'
    $valid = Read-MethodBody ($crest.MainModule.GetType('WaveHarmonic.Crest.IQueryProvider')) 'RetrieveSucceeded'
    Assert-Contract $valid 'ldarg.1; ldc.i4.1; and; ldc.i4.0; ceq; ret' 'RetrieveSucceeded checks the retrieval bit independently of the numeric height'
    $heights = Read-MethodBody ($crest.MainModule.GetType('WaveHarmonic.Crest.QueryBase')) 'RetrieveResults'
    Assert-Contract $heights '*ldfld _ResultSegments; ldarg.1; *callvirt TryGetValue; brtrue*; ldc.i4.0; ret*get_SeaLevel*ldflda _QueryResults*get_x; add; call get_Item; ldfld y; add; stelem.r4*' 'Retrieved heights use the owner segment and add sea level to wave displacement'
} finally {
    $crest.Dispose()
}
