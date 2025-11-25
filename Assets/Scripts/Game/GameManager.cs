using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class GameManager : MonoBehaviour
{
    public PlayerConfig player1;
    public PlayerConfig player2;

    public Transform p1Spawn;
    public Transform p2Spawn;

    public GameObject fighterPrefab;

    [Header("Respawn")]
    [Tooltip("Seconds to wait before respawning a dead fighter.")]
    public float respawnDelay = 2f;

    // Runtime references to current instances and their spawn positions
    private GameObject _p1Instance;
    private GameObject _p2Instance;
    private Vector3 _p1SpawnPos;
    private Vector3 _p2SpawnPos;

    void Start()
    {
        _p1SpawnPos = p1Spawn.position;
        _p2SpawnPos = p2Spawn.position;

        _p1Instance = SpawnFighter(player1, _p1SpawnPos, true);
        _p2Instance = SpawnFighter(player2, _p2SpawnPos, false);

        // Wire AI targets if any (initial)
        WireAiTargets();
    }

    // Respawn routine: destroys dead instance then spawns a fresh one and re-wires AI.
    IEnumerator RespawnRoutine(GameObject deadGo, PlayerConfig cfg, Vector3 spawnPos, bool leftSide)
    {
        Debug.Log($"Respawning '{deadGo?.name ?? "unknown"}' in {respawnDelay:F1}s", this);
        yield return new WaitForSeconds(respawnDelay);

        // If deadGo still exists, destroy it to ensure a clean state.
        if (deadGo != null)
        {
            Destroy(deadGo);
        }

        // Spawn fresh instance and update runtime references
        var newGo = SpawnFighter(cfg, spawnPos, leftSide);

        // Re-wire targets so AIInputs point to the new instance
        WireAiTargets();

        Debug.Log($"Respawned '{newGo.name}' at {spawnPos}", this);
    }

    // Ensures AIInput.target for both fighters (if present) point to the other fighter.
    private void WireAiTargets()
    {
        if (_p1Instance != null)
        {
            var ai1 = _p1Instance.GetComponentInChildren<AIInput>(true);
            if (ai1 != null && _p2Instance != null) ai1.target = _p2Instance.transform;
        }
        if (_p2Instance != null)
        {
            var ai2 = _p2Instance.GetComponentInChildren<AIInput>(true);
            if (ai2 != null && _p1Instance != null) ai2.target = _p1Instance.transform;
        }
    }

    GameObject SpawnFighter(PlayerConfig cfg, Vector3 pos, bool leftSide)
    {
        var go = Instantiate(fighterPrefab, pos, Quaternion.identity);
        go.name = cfg.isAI ? (leftSide ? "P1_AI" : "P2_AI") : (leftSide ? "P1" : "P2");

        var fc = go.GetComponent<FighterController>();
        var hp = go.GetComponent<Health>();
        fc.stats = cfg.stats;
        fc.weapon = cfg.weapon;

        // Plug input source
        IFighterInput i; // to force compile
        if (cfg.isAI)
        {
            var agent = go.GetComponent<FighterAgent>() ?? go.AddComponent<FighterAgent>();
            fc.inputSource = agent; // FighterAgent.Initialize also sets this, but do it explicitly
        }
        else
        {
            var hi = go.AddComponent<HumanInput>();
            if (leftSide)
            {
                hi.left = KeyCode.A; hi.right = KeyCode.D; hi.jump = KeyCode.W; hi.attack = KeyCode.F; hi.block = KeyCode.G;
            }
            else
            {
                hi.left = KeyCode.LeftArrow; hi.right = KeyCode.RightArrow; hi.jump = KeyCode.UpArrow; hi.attack = KeyCode.K; hi.block = KeyCode.L;
            }
            fc.inputSource = hi;
            Debug.Log($"Spawned '{go.name}': inputSource='{fc.inputSource?.GetType().Name ?? "null"}' isAI={cfg.isAI}", go);
        }

        // Damage reduction while blocking: intercept Health.TakeHit via wrapper (simple example)
        var block = go.AddComponent<BlockState>();
        hp.OnDamaged += _ => { /* UI hook point */ };

        // Store runtime instance + spawn pos
        if (leftSide)
        {
            _p1Instance = go;
            _p1SpawnPos = pos;
        }
        else
        {
            _p2Instance = go;
            _p2SpawnPos = pos;
        }

        // Subscribe to death -> respawn and log winner. Capture local copies for closure safety.
        var capturedGo = go;
        var capturedCfg = cfg;
        var capturedPos = pos;
        var capturedLeft = leftSide;
        hp.OnDeath += () =>
        {
            // Determine opponent name (best-effort)
            string winnerName;
            if (capturedLeft)
            {
                winnerName = _p2Instance != null ? _p2Instance.name : "Player2";
            }
            else
            {
                winnerName = _p1Instance != null ? _p1Instance.name : "Player1";
            }

            Debug.Log($"Round result: Winner = {winnerName}", this);

            // Start respawn coroutine for this instance
            StartCoroutine(RespawnRoutine(capturedGo, capturedCfg, capturedPos, capturedLeft));
        };

        return go;
    }
}


public class BlockState : MonoBehaviour
{
    public FighterController fighter;
    public Health health;
    void Awake()
    {
        fighter = GetComponent<FighterController>();
        health = GetComponent<Health>();
    }

    // Placeholder for centralized damage reduction / block handling if you want to migrate logic later.
    public void ApplyDamage(float dmg)
    {
        if (fighter && fighter.enabled)
        {
            // Intentionally left blank: hitbox currently handles block reduction.
        }
    }
}
