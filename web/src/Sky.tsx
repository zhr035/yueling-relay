const stars = Array.from({ length: 74 }, (_, i) => ({ x: (i * 313.77) % 1000, y: (i * i * 7.35) % 205 }))
export function Sky() {
  return (
    <div className="sky" aria-hidden="true">
      <svg viewBox="0 0 1000 240" preserveAspectRatio="none">
        <defs>
          <linearGradient id="ridge" x2="0" y2="1">
            <stop stopColor="var(--peak)" />
            <stop offset="1" stopColor="var(--valley)" />
          </linearGradient>
          <path id="star" d="M0 -7 Q1 -1 5 0 Q1 1 0 7 Q-1 1 -5 0 Q-1 -1 0 -7" />
          <path id="pagoda" d="M-8 0V-13H-14Q-5 -15 0 -21Q5 -15 14 -13H8V0Z" />
          <path id="pine" d="M0 0l-7 0 4 -6 -3 1 4 -7 -3 2 5 -14 5 14 -3 -2 4 7 -3 -1 4 6Z" />
        </defs>
        <g fill="var(--star)">
          {stars.map(({ x, y }, i) =>
            i % 7 ? (
              <circle key={i} cx={x} cy={y} r={i % 3 === 0 ? 1.2 : 0.75} opacity={0.3 + (i % 5) / 8} />
            ) : (
              <use key={i} href="#star" x={x} y={y} />
            ),
          )}
        </g>
        <g fill="url(#ridge)">
          <path
            opacity=".45"
            d="M0 142L26 153 61 141 93 160 110 157 230 204 330 193 371 161 394 153 421 129 439 144 458 139 523 174 601 145 633 150 718 196 855 142 881 147 954 99 978 112 1000 96V240H0Z"
          />
          <path
            opacity=".75"
            d="M0 173L80 166 201 214 344 181 381 188 481 145 496 148 505 140 524 151 542 151 614 189 737 205 810 169 835 175 899 136 936 159 1000 122V240H0Z"
          />
          <path d="M0 176L112 216 226 223 389 191 422 193 466 172 521 189 560 182 643 210 768 213 824 200 886 174 912 177 932 164 953 166 1000 144V240H0Z" />
        </g>
        <g fill="var(--valley)">
          <g transform="translate(934 169)">
            <use href="#pagoda" />
            <use href="#pagoda" transform="translate(0 -12) scale(.81)" />
            <use href="#pagoda" transform="translate(0 -22) scale(.63)" />
            <path d="M-1 -32L0 -44 1 -32" />
          </g>
          {Array.from({ length: 34 }, (_, i) => (
            <use
              href="#pine"
              key={i}
              transform={
                'translate(' +
                (808 + i * 6) +
                ' ' +
                (211 - i * 1.45 + Math.cos(i * 0.67) * 5) +
                ') scale(' +
                (0.3 + ((i * 7) % 13) / 14) +
                ')'
              }
            />
          ))}
          <path d="M0 207Q93 238 260 229T460 210T652 233Q800 230 889 188L926 184 1000 150V240H0Z" />
        </g>
      </svg>
      <div className="luna">
        <i />
        <img src="/yueling-mascot.png" alt="" />
      </div>
    </div>
  )
}
