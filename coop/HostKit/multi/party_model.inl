// SPDX-License-Identifier: GPL-3.0-only
// The wire role, model selector and owner-child index are different identifiers.
bool party_header(const Bytes& b,uint32_t owner,unsigned kind,unsigned model) {
    return owner && b.size()>=39 && b[0]==9 && !b[1] && !b[2] &&
           13u+b[11]+256u*b[12]==b.size() && b[13]==kind &&
           u32_at(b,3)==owner && u32_at(b,18)==owner && u32_at(b,35)==model;
}
bool party_model_copy(Bytes& user,Bytes& body,uint32_t owner,uint32_t actor,uint32_t model) {
    if ((model!=4 && model!=6) || !party_header(user,owner,1,1) ||
        !actor || u32_at(user,14)!=actor) return false;
    const auto f=character_no::find(user,body);
    if (!f.ok || f.user_at!=0x17 || f.body_base+39>body.size() ||
        f.second_at<39 || std::memcmp(body.data()+f.body_base,user.data(),39)!=0) return false;
    for(auto p:{user.data(),body.data()+f.body_base}) std::memcpy(p+35,&model,4);
    return true;
}
struct PartySelection {
    struct Member { uint32_t actor=0; unsigned child=0; };
    Member damiane{},oongka{};
    uint32_t model=1,selector=0,expected=0;
    uint64_t started=0,until=0;
    unsigned matches=0;
    Member member(uint32_t id) const {
        return id==4 ? damiane : id==6 ? oongka : Member{};
    }
    unsigned role() const { return model==6 ? 3u : model==4 ? 2u : 1u; }
    uint32_t generation(uint32_t gen) const { return gen ? gen*4u+role() : 0u; }
    bool learn(const Bytes& record,uint32_t owner) {
        if (record.size()<39) return false;
        const auto id=u32_at(record,35), actor=u32_at(record,14);
        if ((id!=4 && id!=6) || !party_header(record,owner,4,id) ||
            u32_at(record,31)!=owner || record[22]>=32 || !keys::is_game_world_key(actor)) return false;
        const auto other=member(id==4 ? 6 : 4);
        if (actor==other.actor || (other.actor && record[22]==other.child)) return false;
        auto& entry=id==4 ? damiane : oongka;
        if (entry.actor==actor && entry.child==record[22]) return false;
        if (expected==id) matches=0;
        entry={actor,record[22]};
        return true;
    }
    void wait_for(uint32_t id,uint64_t deadline) {
        expected=id; until=deadline; matches=0;
    }
    // A save can load with a companion already selected. The focus ack
    // precedes the first usable world position by tens of seconds on 4090.
    void focus(uint32_t player,uint32_t target,uint64_t now) {
        if (!player || !target || selector) return;
        const auto id=target==player ? 1u : target==damiane.actor ? 4u : target==oongka.actor ? 6u : 0u;
        if (id && id!=model && !expected) wait_for(id,now+90000);
    }
    void select(uint32_t id,uint64_t now) {
        selector=(id==1 || id==4 || id==6) ? id : 0;
        started=now; wait_for(0,0);
    }
    void begin(uint64_t now) {
        wait_for(now-started<=10000 ? selector : 0,now+10000);
        selector=0;
    }
    bool pending(uint64_t now) {
        if (selector && now-started>10000) selector=0;
        if (now>until) wait_for(0,0);
        return expected!=0;
    }
    bool commit() {
        const bool changed=model!=expected;
        model=expected; wait_for(0,0);
        return changed;
    }
    bool confirm(unsigned buff_role,uint64_t now) {
        if (!pending(now)) return false;
        if ((buff_role==1 && expected==1) ||
            (buff_role==2 && expected==4 && damiane.actor)) return commit();
        return false;
    }
    // Companion-to-companion transitions emit no Kliff buff change. Require
    // two unambiguous position samples after a real switch or focus ack.
    template<class Distance> bool observe(uint32_t player,uint64_t now,Distance distance) {
        if (!pending(now)) return false;
        const uint32_t target=expected==1 ? player : member(expected).actor;
        const auto range=target && player ? distance(target) : -1.0f;
        if (!(range>=0 && range<=0.80f)) { matches=0; return false; }
        for (auto key : {player,damiane.actor,oongka.actor}) {
            if (key && key!=target && !(distance(key)>1.5f)) { matches=0; return false; }
        }
        return ++matches>=2 && commit();
    }
};
